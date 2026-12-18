using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The email a signed-in person gets when they start following a page. It carries the same
// per-page unsubscribe link as a page-change email, so the person can stop it from the inbox.
//
// It checks at send time that the person still follows the page, then the sending switch, the
// outbox pause, suppression and the 24 hour wait. A welcome for a page that was unfollowed in
// the meantime is dropped.
//
// This must never make the follow fail. The follow is already saved when this runs, so every
// failure here is logged and swallowed.
public sealed class PageFollowWelcomeService(
    IPortalDbContext dbContext,
    ISubscriberTokenService tokens,
    INotificationMailer mailer,
    IPageNodeService pages,
    INotifyRuntime notify,
    INotificationOutbox outbox,
    ILogger<PageFollowWelcomeService> logger,
    TimeProvider? clock = null)
    : IPageFollowWelcomeService
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task SendAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || pageNodeId == Guid.Empty) return;

        try
        {
            var subscriber = await dbContext.Subscribers
                .Where(s => s.UserSub == userSub)
                .Select(s => new { s.Id, s.EmailNormalised })
                .SingleOrDefaultAsync(cancellationToken);
            if (subscriber is null) return;

            var page = await pages.GetNodeByIdAsync(pageNodeId);
            if (page is null) return;

            // The welcome runs after the follow request has ended, so the person may have
            // unfollowed since. A welcome for a page nobody on this address follows is dropped:
            // nothing is sent, reserved or minted, and no email log row is written. This is the
            // same test the outbox makes before it sends a page-change email (any confirmed row
            // for the address that follows the page).
            var stillFollowing = await dbContext.PageSubscriptions.AnyAsync(
                p => p.PageNodeId == pageNodeId
                    && p.Subscriber.EmailNormalised == subscriber.EmailNormalised
                    && p.Subscriber.ConfirmedAtUtc != null,
                cancellationToken);
            if (!stillFollowing) return;
// The welcome runs after the follow request has ended, so the person may have            // unfollowed since. A welcome for a page nobody on this address follows is dropped:            // nothing is sent, reserved or minted, and no email log row is written. This is the            // same test the outbox makes before it sends a page-change email (any confirmed row            // for the address that follows the page).            var stillFollowing = await dbContext.PageSubscriptions.AnyAsync(                p => p.PageNodeId == pageNodeId                    && p.Subscriber.EmailNormalised == subscriber.EmailNormalised                    && p.Subscriber.ConfirmedAtUtc != null,                cancellationToken);            if (!stillFollowing) return;

            // The sending switch is read again on each call. When it is off, no email goes and no
            // link is minted, so no live link points at an email that was never sent. The skip
            // leaves a "not sent" row in the email log, as a mocked confirmation does.
            if (!await notify.IsSendingEnabledAsync(cancellationToken))
            {
                await mailer.LogPageFollowWelcomeNotSentAsync(
                    subscriber.EmailNormalised, page.Title, page.Path, NotifyMockReason.SendingOff, cancellationToken);
                return;
            }

            // The outbox pause follows a Notify key that was rejected or a Notify outage. A welcome
            // is optional, so while the pause lasts it is skipped, not queued. Nothing is reserved
            // or minted, so the person can still get a welcome after the pause.
            if (await outbox.IsPausedAsync(cancellationToken)) return;

            // Address-level, like every other send: a bounce on any row for this address stops mail.
            if (await AddressSuppression.IsSuppressedAsync(dbContext, subscriber.EmailNormalised, cancellationToken))
            {
                return;
            }

            // One welcome for each person and page in 24 hours, so a follow, unfollow, follow loop
            // does not send a stream of emails. The wait is reserved before the send (see
            // ReserveAsync), so two welcomes that run at once cannot both pass it.
            var token = await ReserveAsync(subscriber.Id, pageNodeId, cancellationToken);
            if (token is null) return;

            // A throw keeps the reservation and leaves the link live: the outcome is unknown.
            var result = await mailer.SendPageFollowWelcomeAsync(
                subscriber.EmailNormalised, page.Title, page.Path, EmailLinkRedaction.UnsubscribePath(token),
                cancellationToken);

            // Sent: the reservation stands. MayHaveGone (a timeout after Notify may have accepted
            // the email): the person may have it, so its unsubscribe link keeps working and the
            // wait stands too. NotSent or Mocked: nobody got an email, so no live link may point at
            // it and the wait is given back. A mocked welcome is only in the log.
            if (result is DirectSendResult.NotSent or DirectSendResult.Mocked)
            {
                var hash = SubscriberTokenService.HashForLookup(token);
                var now = _clock.GetUtcNow().UtcDateTime;
                await dbContext.SubscriberTokens
                    .Where(t => t.TokenHash == hash)
                    .ExecuteUpdateAsync(
                        u => u.SetProperty(t => t.EmailedAtUtc, (DateTime?)null)
                            .SetProperty(t => t.RevokedAtUtc, now),
                        cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ids only: the exception message could carry the address.
            logger.LogWarning(
                "The welcome email for page {PageNodeId} was not sent: {ExceptionType}.",
                pageNodeId, ex.GetType().Name);
        }
    }

    // Returns the welcome's unsubscribe link, with the wait already marked on it, or null when a
    // welcome for this person and page is within the wait. The mark is EmailedAtUtc on the welcome's
    // own link. It is given back when nobody got the email, so a failed send does not start the
    // wait. A page-change email's link has no mark. The check and the mark run under a transaction
    // lock for the person and page, so a second welcome waits for the first one's mark.
    private async Task<string?> ReserveAsync(Guid subscriberId, Guid pageNodeId, CancellationToken cancellationToken)
    {
        string? token = null;
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // A retry after a transient fault re-runs this whole delegate. The link the failed attempt
            // added is let go, or the retry would save it alongside its own.
            token = null;
            foreach (var entry in dbContext.ChangeTracker.Entries<SubscriberToken>()
                         .Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            var lockKey = $"page-follow-welcome:{subscriberId:N}:{pageNodeId:N}";
            await dbContext.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);

            var now = _clock.GetUtcNow().UtcDateTime;
            var since = now - Cooldown;
            var unsubscribeScope = nameof(SubscriberTokenScope.UnsubscribePage);
            var recent = await dbContext.SubscriberTokens.AnyAsync(
                t => t.SubscriberId == subscriberId && t.PageNodeId == pageNodeId
                     && t.Scope == unsubscribeScope && t.EmailedAtUtc >= since,
                cancellationToken);
            if (recent) return;

            var minted = await tokens.MintAsync(
                subscriberId, SubscriberTokenScope.UnsubscribePage,
                pageNodeId: pageNodeId, cancellationToken: cancellationToken);
            var hash = SubscriberTokenService.HashForLookup(minted);
            await dbContext.SubscriberTokens
                .Where(t => t.TokenHash == hash)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailedAtUtc, now), cancellationToken);
            token = minted;
        }, cancellationToken);
        return token;
    }
}
