using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The email a signed-in person gets when they start following a page. It carries the same
// per-page unsubscribe link as a page-change email, so the person can stop it from the inbox.
//
// This must never make the follow fail. The follow is already saved when this runs, so every
// failure here is logged and swallowed.
public sealed class PageFollowWelcomeService : IPageFollowWelcomeService
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);

    private readonly IPortalDbContext _dbContext;
    private readonly ISubscriberTokenService _tokens;
    private readonly INotificationMailer _mailer;
    private readonly IPageNodeService _pages;
    private readonly INotifyRuntime _notify;
    private readonly ILogger<PageFollowWelcomeService> _logger;
    private readonly TimeProvider _clock;

    public PageFollowWelcomeService(
        IPortalDbContext dbContext,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IPageNodeService pages,
        INotifyRuntime notify,
        ILogger<PageFollowWelcomeService> logger,
        TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _tokens = tokens;
        _mailer = mailer;
        _pages = pages;
        _notify = notify;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task SendAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || pageNodeId == Guid.Empty) return;

        try
        {
            var subscriber = await _dbContext.Subscribers
                .Where(s => s.UserSub == userSub)
                .Select(s => new { s.Id, s.EmailNormalised })
                .SingleOrDefaultAsync(cancellationToken);
            if (subscriber is null) return;

            // The sending switch is read again on each call. When it is off, no email goes and no
            // link is minted, so no live link points at an email that was never sent.
            if (!await _notify.IsSendingEnabledAsync(cancellationToken)) return;

            // Address-level, like every other send: a bounce on any row for this address stops mail.
            if (await AddressSuppression.IsSuppressedAsync(_dbContext, subscriber.EmailNormalised, cancellationToken))
            {
                return;
            }

            var page = await _pages.GetNodeByIdAsync(pageNodeId);
            if (page is null) return;

            // One welcome for each person and page in 24 hours, so a follow, unfollow, follow loop
            // does not send a stream of emails. The mark is EmailedAtUtc on the welcome's own link,
            // set only after the send went. A link revoked after a failed send has no mark, so a
            // failed send does not start the wait. A page-change email's link has no mark either.
            var since = _clock.GetUtcNow().UtcDateTime - Cooldown;
            var unsubscribeScope = nameof(SubscriberTokenScope.UnsubscribePage);
            var recent = await _dbContext.SubscriberTokens.AnyAsync(
                t => t.SubscriberId == subscriber.Id && t.PageNodeId == pageNodeId
                     && t.Scope == unsubscribeScope && t.EmailedAtUtc >= since,
                cancellationToken);
            if (recent) return;

            var token = await _tokens.MintAsync(
                subscriber.Id, SubscriberTokenScope.UnsubscribePage,
                pageNodeId: pageNodeId, cancellationToken: cancellationToken);

            // A throw leaves the link live: the outcome is unknown, as for every other send.
            var sent = await _mailer.SendPageFollowWelcomeAsync(
                subscriber.EmailNormalised, page.Title, page.Path, EmailLinkRedaction.UnsubscribePath(token),
                cancellationToken);

            if (sent)
            {
                var hash = SubscriberTokenService.HashForLookup(token);
                var now = _clock.GetUtcNow().UtcDateTime;
                await _dbContext.SubscriberTokens
                    .Where(t => t.TokenHash == hash)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailedAtUtc, now), cancellationToken);
            }
            else
            {
                // The email certainly did not go, so no live link may point at it.
                await _tokens.RevokeAsync(token, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ids only: the exception message could carry the address.
            _logger.LogWarning(
                "The welcome email for page {PageNodeId} was not sent: {ExceptionType}.",
                pageNodeId, ex.GetType().Name);
        }
    }
}
