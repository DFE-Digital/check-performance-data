using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Write side of subscriptions for a signed-in person. Lives in Persistence alongside
// SubscriptionReader and ShareTokenService, for the same reason: it is a small amount of logic
// wrapped around the shared DbContext, and the seam the Web layer depends on is the interface.
//
// Every method is idempotent. The unique indexes make that a guarantee rather than a hope — a
// read-then-insert races a double-submitted form, so the insert is attempted and a unique violation
// is read as "already done" rather than propagated.
public sealed class SubscriptionService : ISubscriptionService
{
    private readonly IPortalDbContext _dbContext;

    public SubscriptionService(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> FollowPageAsync(
        SubscriberIdentity identity, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (pageNodeId == Guid.Empty || !HasAddress(identity)) return false;

        // A page that does not exist (or is deleted: the query filter hides it) has nothing to follow,
        // and the insert would fail on the foreign key.
        if (!await _dbContext.PageNodes.AnyAsync(p => p.Id == pageNodeId, cancellationToken)) return false;

        var subscriber = await EnsureSubscriberAsync(identity, cancellationToken);

        if (await _dbContext.PageSubscriptions.AnyAsync(
                s => s.SubscriberId == subscriber.Id && s.PageNodeId == pageNodeId, cancellationToken))
        {
            return false;
        }

        _dbContext.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = pageNodeId,
            CreatedAtUtc = DateTime.UtcNow
        });

        // False when a double-submitted form lost the race: the other request made the follow, so
        // it is the one that sends the welcome email.
        return await SaveToleratingDuplicateAsync(cancellationToken);
    }

    public async Task UnfollowPageAsync(
        string userSub, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || pageNodeId == Guid.Empty) return;

        await _dbContext.PageSubscriptions
            .Where(s => s.PageNodeId == pageNodeId && s.Subscriber.UserSub == userSub)
            .ExecuteDeleteAsync(cancellationToken);

        await RevokeConfirmLinksAsync(userSub, null, pageNodeId, cancellationToken);
    }

    public async Task<JoinListResult> JoinListAsync(
        SubscriberIdentity identity, string listKey, SubscriberNames? typedNames = null,
        CancellationToken cancellationToken = default)
    {
        var list = await FindListAsync(listKey, cancellationToken);

        // Unknown or closed: nothing to join. Silent rather than an error, because the control that
        // posted here only renders for an open list — reaching this means the list closed between
        // render and click, and telling the visitor off for that would be perverse.
        if (list is not { IsActive: true } || !HasAddress(identity)) return JoinListResult.Done;

        // A list that requires names cannot take a member with none. Someone already on the list is
        // never asked again, and nothing is stored (not even a subscriber row) when names are missing.
        if (list.NameCollection == NameCollection.Required
            && string.IsNullOrWhiteSpace(typedNames?.First ?? identity.FirstName)
            && string.IsNullOrWhiteSpace(typedNames?.Last ?? identity.LastName))
        {
            var alreadyMember = await _dbContext.ListSubscriptions.AnyAsync(
                s => s.MailingListId == list.Id && s.Subscriber.UserSub == identity.UserSub, cancellationToken);
            return alreadyMember ? JoinListResult.Done : JoinListResult.NamesNeeded;
        }

        var subscriber = await EnsureSubscriberAsync(identity, cancellationToken);

        if (await _dbContext.ListSubscriptions.AnyAsync(
                s => s.SubscriberId == subscriber.Id && s.MailingListId == list.Id, cancellationToken))
        {
            return JoinListResult.Done;
        }

        var collectsNames = list.NameCollection != NameCollection.None;

        // A name typed directly on the join form wins over whatever the sign-in claims carried —
        // the caller only supplies one when the claims came back blank for a list that needs a name.
        var firstName = typedNames?.First ?? identity.FirstName;
        var lastName = typedNames?.Last ?? identity.LastName;

        _dbContext.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            MailingListId = list.Id,
            CreatedAtUtc = DateTime.UtcNow,
            FirstName = collectsNames ? ClampName(firstName) : null,
            LastName = collectsNames ? ClampName(lastName) : null
        });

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

        await _dbContext.ListSubscriptions
            .Where(s => s.MailingListId == list.Id && s.Subscriber.UserSub == userSub)
            .ExecuteDeleteAsync(cancellationToken);

        await RevokeConfirmLinksAsync(userSub, list.Id, null, cancellationToken);
    }

    public async Task<SubscriptionPreferences> GetPreferencesAsync(
        string userSub, CancellationToken cancellationToken = default)
    {
        var empty = new SubscriptionPreferences
        {
            Pages = [], Lists = [], HasAnySubscription = false
        };

        if (string.IsNullOrWhiteSpace(userSub)) return empty;

        var found = await _dbContext.Subscribers
            .Where(s => s.UserSub == userSub)
            .Select(s => new { s.Id, s.SuppressedAtUtc, s.EmailNormalised })
            .SingleOrDefaultAsync(cancellationToken);

        if (found is null) return empty;

        var subscriberId = found.Id;

        // Address-level: a bounce recorded against a different row that happens to share this
        // person's address (a second DfE Sign-in account, or an anonymous row not yet merged in)
        // pauses their mail just as much as one recorded against their own row would.
        var suppression = await _dbContext.Subscribers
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
        var followed = await _dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == subscriberId)
            .Select(s => new { s.PageNodeId, s.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var followedIds = followed.Select(f => f.PageNodeId).ToList();

        var nodes = await _dbContext.PageNodes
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
        var joined = await _dbContext.ListSubscriptions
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
            SuppressionReason = suppression?.SuppressionReason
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
        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            var removed = await _dbContext.PageSubscriptions
                .Where(s => s.Subscriber.UserSub == userSub)
                .ExecuteDeleteAsync(cancellationToken);

            // IgnoreQueryFilters: leaving everything includes lists that have since been deleted.
            removed += await _dbContext.ListSubscriptions.IgnoreQueryFilters()
                .Where(s => s.Subscriber.UserSub == userSub)
                .ExecuteDeleteAsync(cancellationToken);

            await RevokeConfirmLinksAsync(userSub, null, null, cancellationToken);

            return removed;
        }, cancellationToken);
    }

    // Leaving ends the confirm links already emailed to the address, the same as an unsubscribe
    // link does: left live, an older link could join the person to the same thing again. Passing
    // no target revokes the links for every list and page.
    private async Task RevokeConfirmLinksAsync(
        string userSub, Guid? mailingListId, Guid? pageNodeId, CancellationToken cancellationToken)
    {
        var address = await _dbContext.Subscribers
            .Where(s => s.UserSub == userSub)
            .Select(s => s.EmailNormalised)
            .FirstOrDefaultAsync(cancellationToken);
        if (address is null) return;

        await ConfirmLinkRevoker.RevokeAsync(
            _dbContext, address, mailingListId, pageNodeId, exceptTokenId: null, cancellationToken);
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
        return _dbContext.MailingLists.SingleOrDefaultAsync(l => l.Key == normalised, cancellationToken);
    }

    // Creates the subscriber row on first subscription, and refreshes the snapshot on every later
    // one so a person who changed organisation does not stay filed under the old one.
    private async Task<Subscriber> EnsureSubscriberAsync(
        SubscriberIdentity identity, CancellationToken cancellationToken)
    {
        var existing = await _dbContext.Subscribers
            .SingleOrDefaultAsync(s => s.UserSub == identity.UserSub, cancellationToken);

        var normalisedEmail = identity.Email.Trim().ToLowerInvariant();

        var laestab = NormaliseLaestab(identity.OrganisationLaestab);

        if (existing is not null)
        {
            // Not EmailNormalised: SubscriberReconciler owns that column. It runs at sign-in, ahead
            // of any request that reaches this method, and already applies the address-move rules
            // (clearing a stale suppression, folding in an anonymous row on the new address). This
            // method is called from later, ordinary requests within that same session — writing the
            // address again here would apply none of those rules and could revert a merge or move.
            existing.DisplayName = identity.DisplayName;
            existing.OrganisationName = identity.OrganisationName;
            existing.Ukprn = identity.Ukprn;
            existing.OrganisationUrn = identity.OrganisationUrn;
            existing.OrganisationLaestab = laestab;
            existing.OrganisationTypeId = identity.OrganisationTypeId;
            existing.LastSeenAtUtc = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return existing;
        }

        var subscriber = new Subscriber
        {
            Id = Guid.NewGuid(),
            UserSub = identity.UserSub,
            EmailNormalised = normalisedEmail,
            DisplayName = identity.DisplayName,
            Origin = "SignedIn",
            // No confirmation step: the identity provider asserted this address at sign-in, which is
            // a stronger proof than a click on a link we emailed.
            ConfirmedAtUtc = DateTime.UtcNow,
            OrganisationName = identity.OrganisationName,
            Ukprn = identity.Ukprn,
            OrganisationUrn = identity.OrganisationUrn,
            OrganisationLaestab = laestab,
            OrganisationTypeId = identity.OrganisationTypeId,
            CreatedAtUtc = DateTime.UtcNow,
            LastSeenAtUtc = DateTime.UtcNow
        };

        _dbContext.Subscribers.Add(subscriber);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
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
            _dbContext.ChangeTracker.RejectPendingChanges();
            return await _dbContext.Subscribers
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
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.UniqueViolation
        })
        {
            // Intentionally swallowed: the row exists, which is what was wanted. The rejected
            // insert and its audit row must not stay tracked for the next save.
            _dbContext.ChangeTracker.RejectPendingChanges();
            return false;
        }
    }

    // Digits only, so a mailing-list export can match on the first three (the local authority)
    // without caring whether the claim arrived as "933/4070" or "9334070". Blank becomes null
    // rather than an empty string, matching every other optional snapshot field on the entity.
    private static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // DfE Sign-in's given_name/family_name claims carry no length limit of their own; the column
    // does (Application.Notifications.SubscriberNameRules.MaxLength) — a claim longer than that
    // must not turn a routine sign-in into a 500 from Postgres's own truncation error.
    private static string? ClampName(string? value)
    {
        var trimmed = Blank(value);
        if (trimmed is null) return null;

        var max = Application.Notifications.SubscriberNameRules.MaxLength;
        if (trimmed.Length <= max) return trimmed;

        // Step back rather than cut between the two halves of a surrogate pair, which would leave
        // a lone surrogate that Postgres refuses to store.
        var length = char.IsHighSurrogate(trimmed[max - 1]) ? max - 1 : max;
        return trimmed[..length];
    }

    private static string? NormaliseLaestab(string? laestab)
    {
        var digits = LaestabNormaliser.Normalise(laestab);
        return digits.Length == 0 ? null : digits;
    }
}
