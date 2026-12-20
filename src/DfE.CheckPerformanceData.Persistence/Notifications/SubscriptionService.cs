using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Write side of subscriptions for a signed-in person. Lives in Persistence alongside
// SubscriptionReader and ShareTokenService, for the same reason: it is a small amount of logic
// wrapped around the shared DbContext, and the seam the Web layer depends on is the interface.
//
// Every method is idempotent. The unique indexes make that a guarantee rather than a hope — a
// read-then-insert races a double-submitted form, so the insert is attempted and a unique violation
// is read as "already done" rather than propagated.
//
// The source check is asked here as well as in the controller: a follow or a join is allowed only
// for a published page that offers it, so no caller can write a subscription for a page or list
// that nothing offers. OpenSignupService asks the same check for the same reason. The rules service
// is required: a join queues its welcome through it, and a missing one would drop every welcome
// without a word.
public sealed class SubscriptionService(
    IPortalDbContext dbContext, IOpenSignupSourceCheck sourceCheck, INotificationRuleService rules,
    ILogger<SubscriptionService>? logger = null, TimeProvider? clock = null) : ISubscriptionService
{
    private readonly ILogger _logger = logger ?? NullLogger<SubscriptionService>.Instance;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<bool> FollowPageAsync(
        SubscriberIdentity identity, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (pageNodeId == Guid.Empty || !HasAddress(identity)) return false;

        // A page that does not exist (or is deleted: the query filter hides it) has nothing to follow,
        // and the insert would fail on the foreign key.
        if (!await dbContext.PageNodes.AnyAsync(p => p.Id == pageNodeId, cancellationToken)) return false;

        // Only a published page that offers following can be followed.
        if (!await sourceCheck.OffersPageFollowAsync(pageNodeId, cancellationToken)) return false;

        var subscriber = await EnsureSubscriberAsync(identity, cancellationToken);

        if (await dbContext.PageSubscriptions.AnyAsync(
                s => s.SubscriberId == subscriber.Id && s.PageNodeId == pageNodeId, cancellationToken))
        {
            return false;
        }

        dbContext.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = pageNodeId,
            CreatedAtUtc = _clock.GetUtcNow().UtcDateTime
        });

        // False when a double-submitted form lost the race: the other request made the follow, so
        // it is the one that sends the welcome email.
        return await SaveToleratingDuplicateAsync(cancellationToken);
    }

    public async Task UnfollowPageAsync(
        string userSub, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || pageNodeId == Guid.Empty) return;

        await SubscriptionRemoval.RemoveAsync(
            dbContext, s => s.UserSub == userSub, pageNodeId, null, cancellationToken, clock: _clock);
    }

    public async Task<JoinListResult> JoinListAsync(
        SubscriberIdentity identity, string listKey, SubscriberNames? typedNames = null,
        CancellationToken cancellationToken = default, Guid? sourcePageNodeId = null)
    {
        var list = await FindListAsync(listKey, cancellationToken);

        // Unknown or closed: nothing to join. Not an error, because the control that
        // posted here only renders for an open list — reaching this means the list closed between
        // render and click, and telling the visitor off for that would be perverse.
        if (list is not { IsActive: true } || !HasAddress(identity)) return JoinListResult.NotJoined;

        // A list that no published page offers cannot be joined from this page. The result is the same
        // as for a closed list: nothing is stored, and the caller says the list is not available.
        if (!await sourceCheck.OffersListAsync(sourcePageNodeId, list.Key, cancellationToken))
            return JoinListResult.NotJoined;

        // A name typed on the names form wins over the sign-in claim. Both pass the same rules as a
        // name typed on the open sign-up form (SubscriberNameRules).
        var first = typedNames?.First ?? identity.FirstName;
        var last = typedNames?.Last ?? identity.LastName;

        // A list that requires names cannot take a member without both. Someone already on the list
        // is never asked again, and nothing is stored (not even a subscriber row) when names are
        // missing. The names are checked again under the list lock, against the setting as it is
        // then. This early check only saves opening a transaction.
        if (SubscriberNameRules.ForSignedInJoin(list.NameCollection, first, last) is null)
            return await NamesMissingResultAsync(list.Id, identity, cancellationToken);

        // One transaction from the list lock to the membership insert, so a delete or a close of
        // the list cannot commit in between (see OpenListLock).
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared inside the delegate, so a retried transaction starts clean.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();

            // The setting is read under the lock. An admin who saves "collect no names" while this
            // join waits must not leave a membership holding names.
            if (await OpenListLock.TakeAsync(dbContext, list.Id, cancellationToken) is not { } collection)
                return JoinListResult.NotJoined;

            var names = SubscriberNameRules.ForSignedInJoin(collection, first, last);
            if (names is null) return await NamesMissingResultAsync(list.Id, identity, cancellationToken);

            return await JoinOpenListAsync(identity, list, names, sourcePageNodeId, cancellationToken);
        }, cancellationToken);
    }

    private async Task<JoinListResult> NamesMissingResultAsync(
        Guid listId, SubscriberIdentity identity, CancellationToken cancellationToken)
    {
        var alreadyMember = await dbContext.ListSubscriptions.AnyAsync(
            s => s.MailingListId == listId && s.Subscriber.UserSub == identity.UserSub, cancellationToken);
        return alreadyMember ? JoinListResult.Done : JoinListResult.NamesNeeded;
    }

    private async Task<JoinListResult> JoinOpenListAsync(
        SubscriberIdentity identity, MailingList list, SubscriberNames names, Guid? sourcePageNodeId,
        CancellationToken cancellationToken)
    {
        var subscriber = await EnsureSubscriberAsync(identity, cancellationToken);

        if (await dbContext.ListSubscriptions.AnyAsync(
                s => s.SubscriberId == subscriber.Id && s.MailingListId == list.Id, cancellationToken))
        {
            return JoinListResult.Done;
        }

        dbContext.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            MailingListId = list.Id,
            CreatedAtUtc = _clock.GetUtcNow().UtcDateTime,
            FirstName = names.First,
            LastName = names.Last,
            SourcePageNodeId = sourcePageNodeId
        });

        // Staged before the save that creates the membership: a join that loses a duplicate race
        // is rolled back together with its welcome. The service sends the welcome by itself, so it
        // records no sender. The member who joined did not send it, and the send history must not
        // hold their DfE Sign-in account.
        await ListWelcomeSend.StageAsync(
            dbContext, rules, subscriber, list, userId: null, _clock, _logger, cancellationToken);

        await SaveToleratingDuplicateAsync(cancellationToken);
        return JoinListResult.Done;
    }

    public async Task LeaveListAsync(
        string userSub, string listKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub)) return;

        // Deliberately does not check IsActive. Closing a list must never trap its members: people
        // may always get out of something they opted into.
        var list = await FindListAsync(listKey, cancellationToken);
        if (list is null) return;

        await SubscriptionRemoval.RemoveAsync(
            dbContext, s => s.UserSub == userSub, null, list.Id, cancellationToken, clock: _clock);
    }

    public async Task<bool> SetCadenceAsync(
        string userSub, string cadence, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || !DigestCadence.IsKnown(cadence)) return false;

        var changed = await dbContext.Subscribers
            .Where(s => s.UserSub == userSub)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.DigestCadence, cadence), cancellationToken);
        return changed > 0;
    }

    public async Task<SubscriptionPreferences> GetPreferencesAsync(
        string userSub, CancellationToken cancellationToken = default)
    {
        var empty = new SubscriptionPreferences
        {
            Pages = [], Lists = [], HasAnySubscription = false
        };

        if (string.IsNullOrWhiteSpace(userSub)) return empty;

        var found = await dbContext.Subscribers
            .Where(s => s.UserSub == userSub)
            .Select(s => new { s.Id, s.SuppressedAtUtc, s.EmailNormalised, s.DigestCadence })
            .SingleOrDefaultAsync(cancellationToken);

        if (found is null) return empty;

        var subscriberId = found.Id;

        // Address-level: a bounce recorded against a different row that happens to share this
        // person's address (a second DfE Sign-in account, or an anonymous row not yet merged in)
        // pauses their mail just as much as one recorded against their own row would.
        var suppression = await dbContext.Subscribers
            .Where(s => s.EmailNormalised == found.EmailNormalised && s.SuppressedAtUtc != null)
            .OrderByDescending(s => s.SuppressedAtUtc)
            .Select(s => new { s.SuppressedAtUtc, s.SuppressionReason })
            .FirstOrDefaultAsync(cancellationToken);
        var suppressedAtUtc = suppression?.SuppressedAtUtc;

        // Two queries rather than a join, deliberately. The page side needs IgnoreQueryFilters —
        // a page an editor has since deleted must still be listed, or the person keeps a
        // subscription they can neither see nor cancel — and EF cannot translate that join together
        // with the projection. Both sides are indexed lookups over one person's rows, so the second
        // round trip costs less than the workarounds.
        var followed = await dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == subscriberId)
            .Select(s => new { s.PageNodeId, s.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var followedIds = followed.Select(f => f.PageNodeId).ToList();

        var nodes = await dbContext.PageNodes
            .IgnoreQueryFilters()
            .Where(p => followedIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Path })
            .ToListAsync(cancellationToken);

        var pages = followed
            .Join(nodes, f => f.PageNodeId, n => n.Id,
                (f, n) => new FollowedPage(n.Id, n.Title, n.Path, f.CreatedAtUtc))
            .OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Projected to an anonymous type and mapped afterwards: EF will not build a positional
        // record inside a translated projection, and the mapping is free on a handful of rows.
        var joined = await dbContext.ListSubscriptions
            .Where(s => s.SubscriberId == subscriberId)
            .Select(s => new
            {
                s.MailingList.Id,
                s.MailingList.Key,
                s.MailingList.Name,
                s.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        var lists = joined
            .Select(l => new JoinedList(l.Id, l.Key, l.Name, l.CreatedAtUtc))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new SubscriptionPreferences
        {
            Pages = pages,
            Lists = lists,
            HasAnySubscription = pages.Count > 0 || lists.Count > 0,
            SuppressedAtUtc = suppressedAtUtc,
            SuppressedEmail = suppressedAtUtc is null ? null : found.EmailNormalised,
            SuppressionReason = suppression?.SuppressionReason,
            Cadence = found.DigestCadence
        };
    }

    public async Task<int> UnsubscribeFromEverythingAsync(
        string userSub, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub)) return 0;

        // The subscriber row itself survives. It carries the suppression state and the audit of what
        // this address has been sent, and deleting it would resurrect the person as a brand-new
        // subscriber the next time anything touched their address. One transaction, so the person
        // is never left with the pages gone and the lists still there.
        // Leaving everything includes lists that have since been deleted.
        return await dbContext.ExecuteInTransactionAsync(
            () => SubscriptionRemoval.RemoveAsync(dbContext, s => s.UserSub == userSub, null, null, cancellationToken, clock: _clock),
            cancellationToken);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    // A sign-in with no email claim has nothing to send to. A subscriber row for it could never be
    // emailed, so following or joining with it creates nothing.
    private static bool HasAddress(SubscriberIdentity identity) =>
        !string.IsNullOrWhiteSpace(identity.Email) && !string.IsNullOrWhiteSpace(identity.UserSub);

    private Task<MailingList?> FindListAsync(string listKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return Task.FromResult<MailingList?>(null);

        var normalised = listKey.Trim().ToLowerInvariant();
        return dbContext.MailingLists.SingleOrDefaultAsync(l => l.Key == normalised, cancellationToken);
    }

    // Creates the subscriber row on first subscription. A later one only notes last-seen: the
    // organisation snapshot is replaced at sign-in alone, because a follow runs on whatever claims
    // the calling session signed in with, and an older session must not overwrite the organisation
    // a newer sign-in stored.
    private async Task<Subscriber> EnsureSubscriberAsync(
        SubscriberIdentity identity, CancellationToken cancellationToken)
    {
        var existing = await dbContext.Subscribers
            .SingleOrDefaultAsync(s => s.UserSub == identity.UserSub, cancellationToken);

        var normalisedEmail = EmailAddressNormaliser.Normalise(identity.Email);

        if (existing is not null)
        {
            // Not EmailNormalised: SubscriberReconciler owns that column. It runs at sign-in, ahead
            // of any request that reaches this method, and already applies the address-move rules
            // (clearing a stale suppression, folding in an anonymous row on the new address). This
            // method is called from later, ordinary requests within that same session — writing the
            // address again here would apply none of those rules and could revert a merge or move.
            SubscriberSnapshot.Touch(existing, _clock.GetUtcNow().UtcDateTime);
            await dbContext.SaveChangesAsync(cancellationToken);
            return existing;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        var subscriber = new Subscriber
        {
            Id = Guid.NewGuid(),
            UserSub = identity.UserSub,
            EmailNormalised = normalisedEmail,
            Origin = "SignedIn",
            // No confirmation step: the identity provider asserted this address at sign-in, which is
            // a stronger proof than a click on a link we emailed.
            ConfirmedAtUtc = now,
            CreatedAtUtc = now
        };
        SubscriberSnapshot.Apply(subscriber, identity, now);

        dbContext.Subscribers.Add(subscriber);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return subscriber;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_subscribers_user_sub"
        })
        {
            // A second request for the same person (a double click, or two tabs on first use)
            // inserted first. Its row is the one to use, as the sibling paths in this file do. The
            // failed row is rejected so that no later save tries it again.
            dbContext.ChangeTracker.RejectPendingChanges();
            return await dbContext.Subscribers
                .SingleAsync(s => s.UserSub == identity.UserSub, cancellationToken);
        }
    }

    // Two tabs, or a double-submitted form, can both pass the existence check and both insert. The
    // unique index turns the loser into a violation, which means "already subscribed" — the end
    // state the caller asked for.
    private async Task<bool> SaveToleratingDuplicateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.UniqueViolation
        })
        {
            // Intentionally swallowed: the row exists, which is what was wanted. The rejected
            // insert and its audit row must not stay tracked for the next save.
            dbContext.ChangeTracker.RejectPendingChanges();
            return false;
        }
    }
}
