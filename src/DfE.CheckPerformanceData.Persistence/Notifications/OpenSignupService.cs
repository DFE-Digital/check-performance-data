using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Double opt-in for mailing-list signup by somebody who is not signed in.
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

        // Checked before anything address-based, so the outcome depends only on what was typed —
        // an enumeration guard, the same reasoning as the rate limit and the accepted-either-way
        // ending below.
        var requested = names ?? SubscriberNames.None;
        var nameValidation = SubscriberNameRules.Validate(list.NameCollection, requested.First, requested.Last);
        if (!nameValidation.IsValid) return OpenSignupOutcome.InvalidName;
        var validatedNames = nameValidation.Names ?? SubscriberNames.None;

        // Two limits, because they stop different things. The per-address limit stops one person's
        // inbox being used as a target; the per-client limit stops one source enumerating many
        // addresses. Either alone leaves the other attack open.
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
                "A mailing-list signup request for list {ListKey} matched a suppressed address; " +
                "no confirmation was sent.", list.Key);
            return OpenSignupOutcome.Accepted;
        }

        // Already on the list and confirmed: send nothing at all. Re-sending a confirmation would
        // let the form be used to mail somebody repeatedly, and the caller cannot tell the
        // difference because the page is identical.
        var alreadyOn = await _dbContext.ListSubscriptions.AnyAsync(
            s => s.SubscriberId == subscriber.Id && s.MailingListId == list.Id, cancellationToken);

        if (alreadyOn && subscriber.ConfirmedAtUtc is not null)
            return OpenSignupOutcome.Accepted;

        var token = await _tokens.MintAsync(
            subscriber.Id, SubscriberTokenScope.ConfirmAddress,
            mailingListId: list.Id, cancellationToken: cancellationToken);

        await ApplyConfirmationLifetimeAsync(token, cancellationToken);

        if (validatedNames.First is not null || validatedNames.Last is not null)
        {
            await ParkPendingNamesAsync(token, validatedNames, cancellationToken);
        }

        // Coordinator decision: an anonymous request's confirmation email never renders the name
        // it was typed with — the mailbox owner has not proved anything yet, so a stranger cannot
        // put a rude (or simply wrong) name in someone else's inbox. The name is only trusted once
        // the click confirms control of the address, at which point it moves onto the membership.
        var sent = await _mailer.SendListConfirmationAsync(
            normalised, list.Name, BuildConfirmUrl(token), SubscriberNames.None, cancellationToken);

        if (!sent)
        {
            // Logged without the address: an operator needs to know confirmations are not going
            // out, and does not need a log full of the addresses of people who tried to sign up.
            _logger.LogWarning(
                "Could not send a mailing-list confirmation for list {ListKey}; the subscriber and " +
                "token were written, so the person can be sent a fresh link.", list.Key);
        }

        // Accepted either way. A Notify outage is ours, not the visitor's, and the row and token
        // already exist so a re-send costs nothing.
        return OpenSignupOutcome.Accepted;
    }

    public async Task<MailingListDto?> ConfirmAsync(
        string token, CancellationToken cancellationToken = default)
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
            || expiry <= DateTime.UtcNow
            || row.MailingListId is not { } listId)
        {
            return null;
        }

        var list = await _dbContext.MailingLists
            .SingleOrDefaultAsync(l => l.Id == listId, cancellationToken);
        if (list is null) return null;

        var subscriber = await _dbContext.Subscribers
            .SingleAsync(s => s.Id == row.SubscriberId, cancellationToken);

        // The click is the proof of control over the address, so this is the moment the row becomes
        // usable — and the moment it may be emailed.
        subscriber.ConfirmedAtUtc ??= DateTime.UtcNow;

        if (!await _dbContext.ListSubscriptions.AnyAsync(
                s => s.SubscriberId == subscriber.Id && s.MailingListId == listId, cancellationToken))
        {
            _dbContext.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(),
                SubscriberId = subscriber.Id,
                MailingListId = listId,
                CreatedAtUtc = DateTime.UtcNow,
                FirstName = row.PendingFirstName,
                LastName = row.PendingLastName
            });
        }

        // Single-use, unlike the unsubscribe tokens. This one grants joining something, so a
        // leaked or replayed link is worth having; an unsubscribe link only ever takes away.
        row.UsedAtUtc = DateTime.UtcNow;
        row.PendingFirstName = null;
        row.PendingLastName = null;

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new MailingListDto
        {
            Id = list.Id, Key = list.Key, Name = list.Name,
            Description = list.Description, IsActive = list.IsActive
        };
    }

    // ── Internals ───────────────────────────────────────────────────────────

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
        // own address into the open form should end up on the list once, attached to the identity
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
        await _dbContext.SaveChangesAsync(cancellationToken);
        return subscriber;
    }

    private async Task ApplyConfirmationLifetimeAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token)!;
        var row = await _dbContext.SubscriberTokens
            .SingleAsync(t => t.TokenHash == hash, cancellationToken);
        row.ExpiresAtUtc = DateTime.UtcNow.Add(_abuse.ConfirmationLifetime);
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
