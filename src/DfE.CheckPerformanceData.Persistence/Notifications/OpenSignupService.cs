using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Double opt-in for mailing-list signup and page following by somebody who is not signed in.
//
// The rule the whole class is built around: nothing this endpoint does may reveal whether an
// address is known to the service. Someone who types a colleague's address must get exactly the
// same page as someone who types their own, or the form becomes a way to test whether a given
// person is on a government mailing list.
public sealed class OpenSignupService(
    IPortalDbContext dbContext,
    ISubscriberTokenService tokens,
    ISignupConfirmationQueue confirmations,
    IRateLimiter rateLimiter,
    IOpenSignupSourceCheck sourceCheck,
    IOptions<NotificationAbuseSettings> abuse,
    ILogger<OpenSignupService> logger,
    INotificationRuleService rules,
    TimeProvider? clock = null) : IOpenSignupService
{
    /// <summary>
    /// How long a confirm link whose email has not gone yet still counts as live. The queue sends
    /// in seconds, so after this the email is taken as lost (for example in a pod restart), and a
    /// repeat request sends a fresh link.
    /// </summary>
    public static readonly TimeSpan UnsentLinkGrace = TimeSpan.FromMinutes(10);

    private readonly NotificationAbuseSettings _abuse = abuse.Value;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<OpenSignupOutcome> RequestAsync(
        string email, string listKey, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default, Guid? sourcePageNodeId = null)
    {
        if (!EmailAddressNormaliser.TryNormalise(email, out var normalised))
            return OpenSignupOutcome.InvalidAddress;

        var list = await FindActiveListAsync(listKey, cancellationToken);
        if (list is null) return OpenSignupOutcome.NoSuchList;

        // The address form is open only from a published page that offers this list to people who
        // are not signed in. The controller asks too; asking here as well means no caller can mail a
        // list that is sign-in only or that no page offers. Checked before the rate limits, so a
        // refusal spends nothing and never depends on the address.
        if (!await sourceCheck.AllowsOpenListSignupAsync(sourcePageNodeId, list.Key, cancellationToken))
            return OpenSignupOutcome.NoSuchList;

        // An anonymous request's confirmation email never renders the name it was typed with (see
        // SignupConfirmationSender). The confirm page shows the name for the owner to approve, edit
        // or clear before it is ever stored against the membership.
        return await StartAsync(
            normalised, clientKey, list.NameCollection, names,
            new PendingTarget(
                $"list {list.Key}", MailingListId: list.Id, PageNodeId: null,
                (subscriberId, ct) => dbContext.ListSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriberId && s.MailingListId == list.Id, ct),
                SignupConfirmationKind.List, list.Name, sourcePageNodeId, list.Key),
            cancellationToken);
    }

    public async Task<OpenSignupOutcome> RequestPageFollowAsync(
        string email, OpenPageFollowSource page, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default)
    {
        if (!EmailAddressNormaliser.TryNormalise(email, out var normalised))
            return OpenSignupOutcome.InvalidAddress;

        // The page must still offer a follow to people who are not signed in. The controller asks
        // too; asking here as well means no caller can mail a follow link for a page that is
        // unpublished, sign-in only or not offered. Checked before the rate limits, so a refusal
        // spends nothing and never depends on the address. It uses the same check as the confirm
        // step. The outcome is the one the list request gives for a source that is not open.
        if (await sourceCheck.GetOpenPageFollowAsync(page.PageId, cancellationToken) is null)
            return OpenSignupOutcome.NoSuchList;

        // Names are optional even when the widget asks for them: a blank name must not stop
        // somebody getting emails about a page. Like a list confirmation, the email never shows
        // the typed name.
        return await StartAsync(
            normalised, clientKey, page.AskName ? NameCollection.Optional : NameCollection.None, names,
            new PendingTarget(
                $"page {page.PageId}", MailingListId: null, PageNodeId: page.PageId,
                (subscriberId, ct) => dbContext.PageSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriberId && s.PageNodeId == page.PageId, ct),
                SignupConfirmationKind.Page, page.Title),
            cancellationToken);
    }

    public async Task<ConfirmSignupPreview?> PreviewConfirmAsync(
        string token, CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveTokenAsync(token, cancellationToken);
        if (resolved is not { } found) return null;

        if (found.Page is { } page)
        {
            var asksNames = found.PageNames != NameCollection.None;
            return new ConfirmSignupPreview(
                string.Empty, page.Title, found.PageNames,
                asksNames ? found.Row.PendingFirstName : null,
                asksNames ? found.Row.PendingLastName : null, page.Id);
        }

        // The list's setting is read now, not at request time. An admin can turn name collection
        // off after the link was sent. The page then shows no parked names, and the confirm step
        // keeps none.
        var list = found.List!;
        var listAsksNames = list.NameCollection != NameCollection.None;
        return new ConfirmSignupPreview(
            list.Key, list.Name, list.NameCollection,
            listAsksNames ? found.Row.PendingFirstName : null,
            listAsksNames ? found.Row.PendingLastName : null);
    }

    public async Task<ConfirmSignupOutcome> ConfirmAsync(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken = default)
    {
        // One transaction from reading the link to the membership insert. A list membership takes
        // a share lock on its list first (see OpenListLock), so a delete or a close of the list
        // cannot commit in between, and the link is not spent when the list has gone.
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared and read inside the delegate, so a retried transaction starts clean.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();
            return await ConfirmInTransactionAsync(token, firstName, lastName, cancellationToken);
        }, cancellationToken);
    }

    private async Task<ConfirmSignupOutcome> ConfirmInTransactionAsync(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken)
    {
        var resolved = await ResolveTokenAsync(token, cancellationToken);
        if (resolved is not { } found) return ConfirmSignupOutcome.Invalid;
        var row = found.Row;

        // The list was open when the link was read. The lock waits for a delete or a close in
        // flight and checks again, so the answer is the same as for a list already closed.
        // The name setting comes from the lock too, because an admin can change it while this
        // waits, and the names are checked against it below.
        NameCollection? lockedCollection = null;
        if (found.List is { } openList)
        {
            lockedCollection = await OpenListLock.TakeAsync(dbContext, openList.Id, cancellationToken);
            if (lockedCollection is null) return ConfirmSignupOutcome.Invalid;
        }

        // Then the subscriber row, so two confirms for one address (a double click, or two links
        // opened at once) take turns. Without it each holds its own link and then waits for the
        // other's when it revokes the address's other links: a deadlock.
        var currentAddress = await dbContext.Database.SqlQuery<string>($"""
            SELECT email_normalised AS "Value" FROM subscribers WHERE id = {row.SubscriberId} FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);

        // The link was minted for one address. A row that has moved to another since (a sign-in
        // moves it) is no longer that mailbox's, so the old mailbox's link joins nothing on it.
        if (currentAddress is null || currentAddress != row.EmailNormalised)
            return ConfirmSignupOutcome.Invalid;

        // Then the link itself, so an unsubscribe that revokes it (SubscriptionRemoval) and this
        // confirm cannot both go ahead. Locked after the list, in the same order as a list delete,
        // which locks the list and then revokes the list's links. The lock may wait for another
        // transaction, so the link's state is read again under it.
        var lockedNow = Now;
        var locked = await dbContext.Database.SqlQuery<bool>($"""
            SELECT (revoked_at_utc IS NULL AND used_at_utc IS NULL AND expires_at_utc > {lockedNow}) AS "Value"
            FROM subscriber_tokens
            WHERE id = {row.Id}
            FOR UPDATE
            """).ToListAsync(cancellationToken);

        // Purged while this request waited: the link is gone, so the answer is the invalid page.
        if (locked.Count == 0) return ConfirmSignupOutcome.Invalid;
        var stillLive = locked[0];

        // Spent or revoked while this request waited. A double click of this link, or a second
        // link for the same address and target clicked at the same moment, has confirmed it: the
        // membership exists, which is what was asked for, so the answer is the same. An
        // unsubscribe that revoked the link has removed the membership, so the link is invalid.
        var confirmedElsewhere = false;
        if (!stillLive)
        {
            var member = found.Page is { } racedPage
                ? await dbContext.PageSubscriptions.AnyAsync(
                    s => s.SubscriberId == row.SubscriberId && s.PageNodeId == racedPage.Id, cancellationToken)
                : await dbContext.ListSubscriptions.AnyAsync(
                    s => s.SubscriberId == row.SubscriberId && s.MailingListId == found.List!.Id, cancellationToken);
            if (!member) return ConfirmSignupOutcome.Invalid;
            confirmedElsewhere = true;
        }

        // The page lets the owner edit or clear whatever was parked at request time, so what is
        // stored is validated as typed here, not trusted from the token. A list applies its own
        // setting, as the sign-up form does: required names must be present, optional ones only
        // well-formed, and a list that collects none keeps none, whatever the form posts. A page
        // follow keeps a name only when the widget still asks for one (read live at confirm, as an
        // editor can turn it off after the link was sent) and a name was parked, and never
        // requires it.
        var collection = found.Page is not null ? found.PageNames : lockedCollection!.Value;
        var nameValidation = SubscriberNameRules.Validate(collection, firstName, lastName);
        if (!nameValidation.IsValid)
        {
            return new ConfirmSignupOutcome(ConfirmSignupResult.InvalidName, null, nameValidation.Errors);
        }
        var names = nameValidation.Names ?? SubscriberNames.None;

        var subscriber = await dbContext.Subscribers
            .SingleAsync(s => s.Id == row.SubscriberId, cancellationToken);

        // The click is the proof of control over the address, so this is the moment the row becomes
        // usable — and the moment it may be emailed. Saved before the follow is written, because
        // the database refuses a page follow for an anonymous row that is not confirmed.
        if (subscriber.ConfirmedAtUtc is null)
        {
            subscriber.ConfirmedAtUtc = Now;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        if (found.Page is { } page)
        {
            if (!await dbContext.PageSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriber.Id && s.PageNodeId == page.Id, cancellationToken))
            {
                dbContext.PageSubscriptions.Add(new PageSubscription
                {
                    Id = Guid.NewGuid(),
                    SubscriberId = subscriber.Id,
                    PageNodeId = page.Id,
                    CreatedAtUtc = Now,
                    FirstName = names.First,
                    LastName = names.Last
                });
            }
        }
        else if (!await dbContext.ListSubscriptions.AnyAsync(
                     s => s.SubscriberId == subscriber.Id && s.MailingListId == found.List!.Id, cancellationToken))
        {
            dbContext.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(),
                SubscriberId = subscriber.Id,
                MailingListId = found.List!.Id,
                CreatedAtUtc = Now,
                FirstName = names.First,
                LastName = names.Last,
                SourcePageNodeId = row.PendingSourcePageNodeId
            });
            await ListWelcomeSend.StageAsync(
                dbContext, rules, subscriber, found.List!, null, _clock, logger, cancellationToken);
        }

        // Single-use, unlike the unsubscribe tokens. This one grants joining something, so a
        // leaked or replayed link is worth having; an unsubscribe link only ever takes away.
        if (!confirmedElsewhere)
        {
            row.UsedAtUtc = Now;
            row.PendingFirstName = null;
            row.PendingLastName = null;
            row.PendingSourcePageNodeId = null;
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        })
        {
            // Two near-simultaneous POSTs of the same link — a double click, or a browser retry —
            // can both pass the membership-exists check above and both try to insert. The loser's
            // insert is the one the unique index refuses; the address ends up subscribed either
            // way, which is the outcome that was asked for, so this reports success rather than a
            // 500 that would leave the person unsure whether they are signed up.
            dbContext.ChangeTracker.Clear();
        }

        // Any other link still live for this address and target is now pointless, and after a later
        // unsubscribe it would be a way back in. Revoked here, once this link has been used.
        await ConfirmLinkRevoker.RevokeAsync(
            dbContext, subscriber.EmailNormalised, found.List?.Id, found.Page?.Id, row.Id, cancellationToken, _clock);

        // Somebody with no DfE Sign-in account cannot open the signed-in settings page, so the
        // confirmed page links to a preferences page of their own.
        var manageToken = subscriber.UserSub is null
            ? await tokens.MintAsync(subscriber.Id, SubscriberTokenScope.ManagePreferences, cancellationToken: cancellationToken)
            : null;

        if (found.Page is { } confirmedPage)
        {
            return new ConfirmSignupOutcome(ConfirmSignupResult.Confirmed, null, [])
            {
                Page = confirmedPage, ManageToken = manageToken
            };
        }

        var list = found.List!;
        return new ConfirmSignupOutcome(
            ConfirmSignupResult.Confirmed,
            new MailingListDto
            {
                Id = list.Id, Key = list.Key, Name = list.Name,
                Description = list.Description, IsActive = list.IsActive, NameCollection = list.NameCollection
            },
            [])
        {
            ManageToken = manageToken
        };
    }

    // ── Internals ───────────────────────────────────────────────────────────

    // What a pending sign-up is for: one list or one page. The description is for logs, and holds
    // no address.
    private sealed record PendingTarget(
        string Description,
        Guid? MailingListId,
        Guid? PageNodeId,
        Func<Guid, CancellationToken, Task<bool>> IsAlreadyMemberAsync,
        SignupConfirmationKind Kind,
        string Title,
        Guid? SourcePageNodeId = null,
        string? ListKey = null);

    private async Task<OpenSignupOutcome> StartAsync(
        string normalised, string clientKey, NameCollection nameCollection, SubscriberNames? names,
        PendingTarget target, CancellationToken cancellationToken)
    {
        // Checked before anything address-based, so the outcome depends only on what was typed —
        // an enumeration guard, the same reasoning as the rate limit and the accepted-either-way
        // ending below.
        var requested = names ?? SubscriberNames.None;
        var nameValidation = SubscriberNameRules.Validate(nameCollection, requested.First, requested.Last);
        if (!nameValidation.IsValid) return OpenSignupOutcome.InvalidName;
        var validatedNames = nameValidation.Names ?? SubscriberNames.None;

        // Two limits, because they stop different things. The per-address limits stop one person's
        // inbox being used as a target; the per-client limit stops one source enumerating many
        // addresses. Either alone leaves the other attack open. List sign-ups and page follows use
        // the same buckets, so offering both adds no mail to one inbox.
        //
        // The client is checked first. A source over its own limit then cannot use up the
        // allowance of an address it names, which would stop the owner signing up themselves.
        //
        // The address limits count against the mailbox, not the address as typed: jane+1@ and
        // jane+2@ reach one inbox. The subscriber row still keeps the address as typed.
        //
        // The service-wide ceiling is checked last, so that only requests which pass the limits
        // above count toward it. The client key comes from a forwarded header, so a source that
        // can change it escapes the per-client limit. The ceiling protects the Notify quota and the
        // sending reputation.
        var mailbox = EmailAddressNormaliser.MailboxKey(normalised);
        if (!await TryAcquireSignupLimitsAsync(
            [
                new SignupLimit(SignupRateLimitKeys.Client(clientKey), _abuse.SignupsPerClientPerWindow, _abuse.SignupWindow),
                new SignupLimit(SignupRateLimitKeys.Address(mailbox), _abuse.SignupsPerAddressPerWindow, _abuse.SignupWindow),
                new SignupLimit(SignupRateLimitKeys.AddressDay(mailbox), _abuse.SignupsPerAddressPerDay, _abuse.SignupDayWindow),
                new SignupLimit(SignupRateLimitKeys.ServiceWide, _abuse.SignupsServiceWidePerWindow, _abuse.SignupWindow)
            ],
            cancellationToken))
        {
            return OpenSignupOutcome.RateLimited;
        }

        var subscriber = await FindOrCreateAnonymousAsync(normalised, cancellationToken);

        // A suppressed address gets no confirmation email: nothing may be sent to it. Checked at the
        // address level (see AddressSuppression), not this row's own flag — FindOrCreateAnonymousAsync
        // prefers a signed-in row for the address, which need not be the row a bounce was recorded
        // against. The page must stay indistinguishable from an ordinary signup either way, so this
        // is accepted the same as any other request rather than answered differently.
        if (await AddressSuppression.IsSuppressedAsync(dbContext, normalised, cancellationToken))
        {
            logger.LogInformation(
                "A sign-up request for {Target} matched a suppressed address; no confirmation was sent.",
                target.Description);
            return OpenSignupOutcome.Accepted;
        }

        // Already a confirmed member: send nothing at all. Re-sending a confirmation would let the
        // form be used to mail somebody repeatedly, and the caller cannot tell the difference
        // because the page is identical.
        if (subscriber.ConfirmedAtUtc is not null
            && await target.IsAlreadyMemberAsync(subscriber.Id, cancellationToken))
        {
            return OpenSignupOutcome.Accepted;
        }

        // One transaction from the subscriber lock to the new link. Two requests for one address
        // take turns, so the second finds the first's link and sends nothing, rather than both
        // finding no link and both mailing the inbox.
        var subscriberId = subscriber.Id;
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        var token = await dbContext.ExecuteInTransactionAsync<string?>(async () =>
        {
            // Cleared inside the delegate, so a retried transaction starts clean.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();

            await dbContext.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM subscribers WHERE id = {subscriberId} FOR UPDATE
                """).ToListAsync(cancellationToken);

            // A link that still works was already emailed for this subscriber and target, so a
            // repeat request sends nothing. Otherwise each request mails the inbox again.
            // The names stay as the request that made the link typed them: anyone
            // can type any address, so a later request must not put its words on the owner's link.
            // This runs before the clean-up below, which would clear the names of that live link.
            if (await KeepLiveLinkAsync(subscriberId, target, cancellationToken)) return null;

            // A repeat request for the same subscriber and target leaves the earlier token's parked
            // name behind otherwise — a stranger-typed name that may be about a different person than
            // the one now signing up, with nothing to ever clear it. The fresh token supersedes it.
            await ClearSupersededPendingNamesAsync(subscriberId, target, cancellationToken);

            return await ConfirmAddressToken.MintAsync(
                dbContext, tokens, Now, _abuse.ConfirmationLifetime, subscriberId,
                target.MailingListId, target.PageNodeId, validatedNames, cancellationToken,
                target.SourcePageNodeId, normalised);
        }, cancellationToken);
        if (token is null) return OpenSignupOutcome.Accepted;

        // The email is queued, not sent here. A known address above returns without an email, so
        // a wait on GOV.UK Notify here would make a new address measurably slower. A background
        // service sends it, and the mailer writes the email log row then.
        var queued = confirmations.TryEnqueue(new SignupConfirmationEmail
        {
            Kind = target.Kind,
            Email = normalised,
            Title = target.Title,
            ConfirmUrl = BuildConfirmUrl(token),
            TokenHash = SubscriberTokenService.HashForLookup(token)!,
            Target = target.Description
        });

        if (!queued)
        {
            // No email holds this link, so it is revoked. Otherwise it would count as a live link
            // and stop a repeat request sending one. Logged without the address, as the sender does
            // for a failed send.
            await RevokeUnsentLinkAsync(token, cancellationToken);
            logger.LogWarning(
                "Could not queue a sign-up confirmation for {Target}; the link was revoked, so a " +
                "repeat request sends a fresh one.", target.Description);
        }

        // Accepted either way. A full queue or a Notify outage is ours, not the visitor's.
        return OpenSignupOutcome.Accepted;
    }

    private sealed record SignupLimit(string Key, int Limit, TimeSpan Window);

    // Takes one attempt from each limit in order. When one refuses, the attempts already taken from
    // the limits before it are given back, so a refused request spends nothing there. A person whose
    // request the service-wide ceiling refuses keeps all their own attempts. The limit that refused
    // keeps its count, so a caller who keeps trying does not slide back under it early. Each attempt
    // and each refund is one atomic statement, so requests that run at the same time never pass a
    // limit; a refund that runs late only makes another request see a count that is too high.
    private async Task<bool> TryAcquireSignupLimitsAsync(
        IReadOnlyList<SignupLimit> limits, CancellationToken cancellationToken)
    {
        var taken = new List<(SignupLimit Limit, RateLimitDecision Decision)>();
        foreach (var limit in limits)
        {
            var decision = await rateLimiter.AcquireAsync(limit.Key, limit.Limit, limit.Window, cancellationToken);
            if (decision.Allowed)
            {
                taken.Add((limit, decision));
                continue;
            }

            // Given back whatever the caller's token says, so a cancelled request spends nothing.
            foreach (var (earlier, acquired) in taken)
            {
                await rateLimiter.RefundAsync(earlier.Key, acquired, CancellationToken.None);
            }

            // The count goes up by one for each attempt, so exactly one request in a window sees
            // the count one past the ceiling. That request logs it, and no other does.
            if (limit.Key == SignupRateLimitKeys.ServiceWide && decision.Count == limit.Limit + 1)
            {
                logger.LogServiceWideLimitReached(limit.Limit, limit.Window);
            }

            return false;
        }

        return true;
    }

    // A page follow token carries a name only when the widget still asks for one and a name was typed.
    private static NameCollection PageNameCollection(SubscriberToken row, bool askName) =>
        askName && (row.PendingFirstName is not null || row.PendingLastName is not null)
            ? NameCollection.Optional
            : NameCollection.None;

    private async Task<(SubscriberToken Row, MailingList? List, ConfirmedPage? Page, NameCollection PageNames)?> ResolveTokenAsync(
        string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        if (hash is null) return null;

        var row = await dbContext.SubscriberTokens
            .SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        // Unknown, revoked, expired, used, or minted for a different purpose — one answer for all
        // of them, so a guess cannot be told from a genuine expired link.
        if (row is null
            || row.RevokedAtUtc is not null
            || row.UsedAtUtc is not null
            || row.Scope != SubscriberTokenScope.ConfirmAddress.ToString()
            || row.ExpiresAtUtc is not { } expiry
            || expiry <= Now)
        {
            return null;
        }

        if (row.PageNodeId is { } pageId)
        {
            // The query filter hides a deleted page, so a link to one is no longer valid.
            var page = await dbContext.PageNodes
                .Where(p => p.Id == pageId)
                .Select(p => new ConfirmedPage(p.Id, p.Title, p.Path))
                .SingleOrDefaultAsync(cancellationToken);
            if (page is null) return null;

            // The page must still take sign-up without sign-in. An editor can turn on "sign-in only"
            // or unpublish the page after the link was sent, and the link must not follow it then.
            // Nothing is spent: the link works again if the page opens again.
            var source = await sourceCheck.GetOpenPageFollowAsync(pageId, cancellationToken);
            return source is null
                ? null
                : (row, null, page, PageNameCollection(row, source.AskName));
        }

        if (row.MailingListId is not { } listId) return null;

        // A closed list takes no new members, so a link sent before it closed is no longer valid.
        var list = await dbContext.MailingLists
            .SingleOrDefaultAsync(l => l.Id == listId && l.IsActive, cancellationToken);
        if (list is null) return null;

        // As for a page follow, the page the sign-up came from must still open the list to people who
        // are not signed in. An editor can turn on "sign-in only", remove the widget or unpublish the
        // page after the link was sent. Nothing is spent: the link works again if the page opens again.
        return await sourceCheck.AllowsOpenListSignupAsync(row.PendingSourcePageNodeId, list.Key, cancellationToken)
            ? (row, list, null, NameCollection.None)
            : null;
    }

    private Task<MailingList?> FindActiveListAsync(string listKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return Task.FromResult<MailingList?>(null);
        var normalised = listKey.Trim().ToLowerInvariant();
        return dbContext.MailingLists
            .SingleOrDefaultAsync(l => l.Key == normalised && l.IsActive, cancellationToken);
    }

    private async Task<Subscriber> FindOrCreateAnonymousAsync(
        string normalisedEmail, CancellationToken cancellationToken)
    {
        var existing = await FindRowForAddressAsync(normalisedEmail, cancellationToken);

        if (existing is not null) return existing;

        var subscriber = new Subscriber
        {
            Id = Guid.NewGuid(),
            UserSub = null,
            EmailNormalised = normalisedEmail,
            Origin = "Anonymous",
            // Stays null until the link is clicked. Nothing may email an unconfirmed row.
            ConfirmedAtUtc = null,
            CreatedAtUtc = Now
        };

        dbContext.Subscribers.Add(subscriber);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return subscriber;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        })
        {
            // A second request for the same address (a double submit, or two tabs) passed the
            // check above and inserted first. Its row is the one to use, the same as the other
            // insert paths here. The failed row is rejected so that no later save tries it again.
            dbContext.ChangeTracker.RejectPendingChanges();
            return (await FindRowForAddressAsync(normalisedEmail, cancellationToken))!;
        }
    }

    // Prefers a signed-in row for the same address, but only when exactly one holds it: somebody
    // who has an account and types their own address into the open form should end up subscribed
    // once, attached to the identity they already have, rather than as a second anonymous row to be
    // merged later. When several accounts share the address (a shared office mailbox; the
    // reconciler tolerates that) no account has a better claim than another, so the sign-up goes on
    // the address's anonymous row instead of an arbitrary account's, and the caller creates that
    // row when it does not exist yet.
    private async Task<Subscriber?> FindRowForAddressAsync(
        string normalisedEmail, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Subscribers
            .Where(s => s.EmailNormalised == normalisedEmail)
            .OrderBy(s => s.CreatedAtUtc).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);

        var signedIn = rows.Where(s => s.UserSub != null).ToList();
        return signedIn.Count == 1
            ? signedIn[0]
            : rows.FirstOrDefault(s => s.UserSub is null);
    }

    // Every earlier ConfirmAddress token for this subscriber and target — live or not — loses
    // whichever name was parked on it. Nothing else ever clears these off a token that goes
    // unused, so without this a stranger's typed name would sit in the database indefinitely.
    // Only the names go. The source page stays: an earlier email may have been delivered although
    // it was recorded as not sent, and a list link with no source page is refused at confirm.
    private async Task ClearSupersededPendingNamesAsync(
        Guid subscriberId, PendingTarget target, CancellationToken cancellationToken)
    {
        var scope = SubscriberTokenScope.ConfirmAddress.ToString();
        var earlier = await dbContext.SubscriberTokens
            .Where(t => t.SubscriberId == subscriberId
                && t.MailingListId == target.MailingListId && t.PageNodeId == target.PageNodeId
                && t.Scope == scope
                && (t.PendingFirstName != null || t.PendingLastName != null))
            .ToListAsync(cancellationToken);

        if (earlier.Count == 0) return;

        foreach (var row in earlier)
        {
            row.PendingFirstName = null;
            row.PendingLastName = null;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    // True when the subscriber has a confirm link for the target that is unused, unrevoked and not
    // expired, and whose email went or can still be in the queue. A link whose send failed, or
    // whose email was lost (a pod restart, say), does not count, so the request sends a fresh link.
    // Such a link is left exactly as it is, names and source page both. It belongs to the request
    // that made it: where the owner lands after confirming, and the page they joined from, come
    // from that request, and a later request for the same address cannot change them.
    private async Task<bool> KeepLiveLinkAsync(
        Guid subscriberId, PendingTarget target, CancellationToken cancellationToken)
    {
        var scope = SubscriberTokenScope.ConfirmAddress.ToString();
        var now = Now;
        var stillQueuedAfter = now - UnsentLinkGrace;
        var live = await dbContext.SubscriberTokens
            .Where(t => t.SubscriberId == subscriberId
                && t.MailingListId == target.MailingListId && t.PageNodeId == target.PageNodeId
                && t.Scope == scope
                && t.UsedAtUtc == null && t.RevokedAtUtc == null
                && (t.ExpiresAtUtc == null || t.ExpiresAtUtc > now)
                && (t.EmailedAtUtc != null
                    || (t.EmailFailedAtUtc == null && t.CreatedAtUtc > stillQueuedAfter)))
            .ToListAsync(cancellationToken);

        // A list link counts only while its source page still opens the list: confirming it would
        // be refused otherwise, and a repeat request through another page would send nothing.
        if (target.ListKey is { } listKey)
        {
            var confirmable = new List<SubscriberToken>();
            foreach (var link in live)
            {
                if (await sourceCheck.AllowsOpenListSignupAsync(link.PendingSourcePageNodeId, listKey, cancellationToken))
                    confirmable.Add(link);
            }
            live = confirmable;
        }

        if (live.Count == 0) return false;

        logger.LogInformation(
            "A sign-up request for {Target} matched a confirm link that still works; no email was sent.",
            target.Description);
        return true;
    }

    private Task RevokeUnsentLinkAsync(string token, CancellationToken cancellationToken) =>
        ConfirmAddressToken.RevokeUnsentAsync(
            dbContext, SubscriberTokenService.HashForLookup(token)!, Now, cancellationToken);

    private static string BuildConfirmUrl(string token) => EmailLinkRedaction.ConfirmPath(token);
}
