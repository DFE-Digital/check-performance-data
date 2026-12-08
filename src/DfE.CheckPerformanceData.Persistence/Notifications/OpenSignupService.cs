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
public sealed class OpenSignupService : IOpenSignupService
{
    private readonly IPortalDbContext _dbContext;
    private readonly ISubscriberTokenService _tokens;
    private readonly INotificationMailer _mailer;
    private readonly IRateLimiter _rateLimiter;
    private readonly NotificationAbuseSettings _abuse;
    private readonly ILogger<OpenSignupService> _logger;

    public OpenSignupService(
        IPortalDbContext dbContext,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IRateLimiter rateLimiter,
        IOptions<NotificationAbuseSettings> abuse,
        ILogger<OpenSignupService> logger)
    {
        _dbContext = dbContext;
        _tokens = tokens;
        _mailer = mailer;
        _rateLimiter = rateLimiter;
        _abuse = abuse.Value;
        _logger = logger;
    }

    public async Task<OpenSignupOutcome> RequestAsync(
        string email, string listKey, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default)
    {
        if (!EmailAddressNormaliser.TryNormalise(email, out var normalised))
            return OpenSignupOutcome.InvalidAddress;

        var list = await FindActiveListAsync(listKey, cancellationToken);
        if (list is null) return OpenSignupOutcome.NoSuchList;

        // An anonymous request's confirmation email never renders the name it was typed with — the
        // mailbox owner has not proved anything yet, so a stranger cannot put a rude (or simply
        // wrong) name in someone else's inbox. The confirm page shows the name for the owner to
        // approve, edit or clear before it is ever stored against the membership.
        return await StartAsync(
            normalised, clientKey, list.NameCollection, names,
            new PendingTarget(
                $"list {list.Key}", MailingListId: list.Id, PageNodeId: null,
                (subscriberId, ct) => _dbContext.ListSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriberId && s.MailingListId == list.Id, ct),
                (confirmUrl, ct) => _mailer.SendListConfirmationAsync(
                    normalised, list.Name, confirmUrl, SubscriberNames.None, ct)),
            cancellationToken);
    }

    public async Task<OpenSignupOutcome> RequestPageFollowAsync(
        string email, OpenPageFollowSource page, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default)
    {
        if (!EmailAddressNormaliser.TryNormalise(email, out var normalised))
            return OpenSignupOutcome.InvalidAddress;

        // Names are optional even when the widget asks for them: a blank name must not stop
        // somebody getting emails about a page. Like a list confirmation, the email never shows
        // the typed name.
        return await StartAsync(
            normalised, clientKey, page.AskName ? NameCollection.Optional : NameCollection.None, names,
            new PendingTarget(
                $"page {page.PageId}", MailingListId: null, PageNodeId: page.PageId,
                (subscriberId, ct) => _dbContext.PageSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriberId && s.PageNodeId == page.PageId, ct),
                (confirmUrl, ct) => _mailer.SendPageFollowConfirmationAsync(
                    normalised, page.Title, confirmUrl, ct)),
            cancellationToken);
    }

    public async Task<ConfirmSignupPreview?> PreviewConfirmAsync(
        string token, CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveTokenAsync(token, cancellationToken);
        if (resolved is not { } found) return null;

        if (found.Page is { } page)
        {
            return new ConfirmSignupPreview(
                string.Empty, page.Title, PageNameCollection(found.Row),
                found.Row.PendingFirstName, found.Row.PendingLastName, page.Id);
        }

        var list = found.List!;
        return new ConfirmSignupPreview(
            list.Key, list.Name, list.NameCollection,
            found.Row.PendingFirstName, found.Row.PendingLastName);
    }

    public async Task<ConfirmSignupOutcome> ConfirmAsync(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveTokenAsync(token, cancellationToken);
        if (resolved is not { } found) return ConfirmSignupOutcome.Invalid;
        var row = found.Row;

        // The page lets the owner edit or clear whatever was parked at request time, so what is
        // stored is validated as typed here, not trusted from the token — format only, never
        // required, because refusing to confirm an address over a blank name would be a worse
        // outcome than an address with no name recorded against it. A list set to collect no names
        // keeps none, whatever the form posts. A page follow keeps a name only when the widget
        // asked for one, which the token shows by its parked name.
        var collection = found.Page is not null ? PageNameCollection(row)
            : found.List!.NameCollection == NameCollection.None ? NameCollection.None
            : NameCollection.Optional;
        var nameValidation = SubscriberNameRules.Validate(collection, firstName, lastName);
        if (!nameValidation.IsValid)
        {
            return new ConfirmSignupOutcome(ConfirmSignupResult.InvalidName, null, nameValidation.Errors);
        }
        var names = nameValidation.Names ?? SubscriberNames.None;

        var subscriber = await _dbContext.Subscribers
            .SingleAsync(s => s.Id == row.SubscriberId, cancellationToken);

        // The click is the proof of control over the address, so this is the moment the row becomes
        // usable — and the moment it may be emailed. Saved before the follow is written, because
        // the database refuses a page follow for an anonymous row that is not confirmed.
        if (subscriber.ConfirmedAtUtc is null)
        {
            subscriber.ConfirmedAtUtc = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        if (found.Page is { } page)
        {
            if (!await _dbContext.PageSubscriptions.AnyAsync(
                    s => s.SubscriberId == subscriber.Id && s.PageNodeId == page.Id, cancellationToken))
            {
                _dbContext.PageSubscriptions.Add(new PageSubscription
                {
                    Id = Guid.NewGuid(),
                    SubscriberId = subscriber.Id,
                    PageNodeId = page.Id,
                    CreatedAtUtc = DateTime.UtcNow,
                    FirstName = names.First,
                    LastName = names.Last
                });
            }
        }
        else if (!await _dbContext.ListSubscriptions.AnyAsync(
                     s => s.SubscriberId == subscriber.Id && s.MailingListId == found.List!.Id, cancellationToken))
        {
            _dbContext.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(),
                SubscriberId = subscriber.Id,
                MailingListId = found.List!.Id,
                CreatedAtUtc = DateTime.UtcNow,
                FirstName = names.First,
                LastName = names.Last
            });
        }

        // Single-use, unlike the unsubscribe tokens. This one grants joining something, so a
        // leaked or replayed link is worth having; an unsubscribe link only ever takes away.
        row.UsedAtUtc = DateTime.UtcNow;
        row.PendingFirstName = null;
        row.PendingLastName = null;

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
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
            _dbContext.ChangeTracker.Clear();
        }

        // Somebody with no DfE Sign-in account cannot open the signed-in settings page, so the
        // confirmed page links to a preferences page of their own.
        var manageToken = subscriber.UserSub is null
            ? await _tokens.MintAsync(subscriber.Id, SubscriberTokenScope.ManagePreferences, cancellationToken: cancellationToken)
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
        Func<string, CancellationToken, Task<bool>> SendConfirmationAsync);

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

        // Two limits, because they stop different things. The per-address limit stops one person's
        // inbox being used as a target; the per-client limit stops one source enumerating many
        // addresses. Either alone leaves the other attack open. List sign-ups and page follows use
        // the same buckets, so offering both adds no mail to one inbox.
        if (!await _rateLimiter.TryAcquireAsync(
                $"signup:addr:{normalised}", _abuse.SignupsPerAddressPerWindow,
                _abuse.SignupWindow, cancellationToken))
        {
            return OpenSignupOutcome.RateLimited;
        }

        if (!await _rateLimiter.TryAcquireAsync(
                $"signup:client:{clientKey}", _abuse.SignupsPerClientPerWindow,
                _abuse.SignupWindow, cancellationToken))
        {
            return OpenSignupOutcome.RateLimited;
        }

        var subscriber = await FindOrCreateAnonymousAsync(normalised, cancellationToken);

        // A suppressed address gets no confirmation email: nothing may be sent to it. Checked at the
        // address level (see AddressSuppression), not this row's own flag — FindOrCreateAnonymousAsync
        // prefers a signed-in row for the address, which need not be the row a bounce was recorded
        // against. The page must stay indistinguishable from an ordinary signup either way, so this
        // is accepted the same as any other request rather than answered differently.
        if (await AddressSuppression.IsSuppressedAsync(_dbContext, normalised, cancellationToken))
        {
            _logger.LogInformation(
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

        // A repeat request for the same subscriber and target leaves the earlier token's parked
        // name behind otherwise — a stranger-typed name that may be about a different person than
        // the one now signing up, with nothing to ever clear it. The fresh token supersedes it.
        await ClearSupersededPendingNamesAsync(subscriber.Id, target, cancellationToken);

        var token = await _tokens.MintAsync(
            subscriber.Id, SubscriberTokenScope.ConfirmAddress,
            pageNodeId: target.PageNodeId, mailingListId: target.MailingListId,
            cancellationToken: cancellationToken);

        await ApplyConfirmationLifetimeAsync(token, cancellationToken);

        if (validatedNames.First is not null || validatedNames.Last is not null)
        {
            await ParkPendingNamesAsync(token, validatedNames, cancellationToken);
        }

        var sent = await target.SendConfirmationAsync(BuildConfirmUrl(token), cancellationToken);

        if (!sent)
        {
            // Logged without the address: an operator needs to know confirmations are not going
            // out, and does not need a log full of the addresses of people who tried to sign up.
            _logger.LogWarning(
                "Could not send a sign-up confirmation for {Target}; the subscriber and token were " +
                "written, so the person can be sent a fresh link.", target.Description);
        }

        // Accepted either way. A Notify outage is ours, not the visitor's, and the row and token
        // already exist so a re-send costs nothing.
        return OpenSignupOutcome.Accepted;
    }

    // A page follow token carries a name only when the widget asked for one and a name was typed.
    private static NameCollection PageNameCollection(SubscriberToken row) =>
        row.PendingFirstName is not null || row.PendingLastName is not null
            ? NameCollection.Optional
            : NameCollection.None;

    private async Task<(SubscriberToken Row, MailingList? List, ConfirmedPage? Page)?> ResolveTokenAsync(
        string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        if (hash is null) return null;

        var row = await _dbContext.SubscriberTokens
            .SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        // Unknown, revoked, expired, used, or minted for a different purpose — one answer for all
        // of them, so a guess cannot be told from a genuine expired link.
        if (row is null
            || row.RevokedAtUtc is not null
            || row.UsedAtUtc is not null
            || row.Scope != SubscriberTokenScope.ConfirmAddress.ToString()
            || row.ExpiresAtUtc is not { } expiry
            || expiry <= DateTime.UtcNow)
        {
            return null;
        }

        if (row.PageNodeId is { } pageId)
        {
            // The query filter hides a deleted page, so a link to one is no longer valid.
            var page = await _dbContext.PageNodes
                .Where(p => p.Id == pageId)
                .Select(p => new ConfirmedPage(p.Id, p.Title, p.Path))
                .SingleOrDefaultAsync(cancellationToken);
            return page is null ? null : (row, null, page);
        }

        if (row.MailingListId is not { } listId) return null;

        // A closed list takes no new members, so a link sent before it closed is no longer valid.
        var list = await _dbContext.MailingLists
            .SingleOrDefaultAsync(l => l.Id == listId && l.IsActive, cancellationToken);
        return list is null ? null : (row, list, null);
    }

    private Task<MailingList?> FindActiveListAsync(string listKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return Task.FromResult<MailingList?>(null);
        var normalised = listKey.Trim().ToLowerInvariant();
        return _dbContext.MailingLists
            .SingleOrDefaultAsync(l => l.Key == normalised && l.IsActive, cancellationToken);
    }

    private async Task<Subscriber> FindOrCreateAnonymousAsync(
        string normalisedEmail, CancellationToken cancellationToken)
    {
        // Prefers a signed-in row for the same address: somebody who has an account and types their
        // own address into the open form should end up subscribed once, attached to the identity
        // they already have, rather than as a second anonymous row to be merged later.
        var existing = await _dbContext.Subscribers
            .Where(s => s.EmailNormalised == normalisedEmail)
            .OrderByDescending(s => s.UserSub != null)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null) return existing;

        var subscriber = new Subscriber
        {
            Id = Guid.NewGuid(),
            UserSub = null,
            EmailNormalised = normalisedEmail,
            Origin = "Anonymous",
            // Stays null until the link is clicked. Nothing may email an unconfirmed row.
            ConfirmedAtUtc = null,
            CreatedAtUtc = DateTime.UtcNow
        };

        _dbContext.Subscribers.Add(subscriber);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return subscriber;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        })
        {
            // A second request for the same address (a double submit, or two tabs) passed the
            // check above and inserted first. Its row is the one to use, the same as the other
            // insert paths here. The failed row is detached so that no later save tries it again.
            _dbContext.Subscribers.Entry(subscriber).State = EntityState.Detached;
            return await _dbContext.Subscribers
                .Where(s => s.EmailNormalised == normalisedEmail)
                .OrderByDescending(s => s.UserSub != null)
                .FirstAsync(cancellationToken);
        }
    }

    private async Task ApplyConfirmationLifetimeAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token)!;
        var row = await _dbContext.SubscriberTokens
            .SingleAsync(t => t.TokenHash == hash, cancellationToken);
        row.ExpiresAtUtc = DateTime.UtcNow.Add(_abuse.ConfirmationLifetime);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    // Every earlier ConfirmAddress token for this subscriber and target — live or not — loses
    // whichever name was parked on it. Nothing else ever clears these off a token that goes
    // unused, so without this a stranger's typed name would sit in the database indefinitely.
    private async Task ClearSupersededPendingNamesAsync(
        Guid subscriberId, PendingTarget target, CancellationToken cancellationToken)
    {
        var scope = SubscriberTokenScope.ConfirmAddress.ToString();
        var earlier = await _dbContext.SubscriberTokens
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

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    // Names ride on the token, not the subscriber row, until the click proves the address —
    // see the SubscriberToken entity's own comment on the pending columns.
    private async Task ParkPendingNamesAsync(string token, SubscriberNames names, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token)!;
        var row = await _dbContext.SubscriberTokens
            .SingleAsync(t => t.TokenHash == hash, cancellationToken);
        row.PendingFirstName = names.First;
        row.PendingLastName = names.Last;
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string BuildConfirmUrl(string token) => $"/notifications/confirm/{token}";
}
