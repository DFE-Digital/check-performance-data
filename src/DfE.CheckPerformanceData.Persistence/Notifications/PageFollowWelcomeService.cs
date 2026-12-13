using DfE.CheckPerformanceData.Application.Notifications;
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
    private readonly IPortalDbContext _dbContext;
    private readonly ISubscriberTokenService _tokens;
    private readonly INotificationMailer _mailer;
    private readonly IPageNodeService _pages;
    private readonly ILogger<PageFollowWelcomeService> _logger;

    public PageFollowWelcomeService(
        IPortalDbContext dbContext,
        ISubscriberTokenService tokens,
        INotificationMailer mailer,
        IPageNodeService pages,
        ILogger<PageFollowWelcomeService> logger)
    {
        _dbContext = dbContext;
        _tokens = tokens;
        _mailer = mailer;
        _pages = pages;
        _logger = logger;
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

            // Address-level, like every other send: a bounce on any row for this address stops mail.
            if (await AddressSuppression.IsSuppressedAsync(_dbContext, subscriber.EmailNormalised, cancellationToken))
            {
                return;
            }

            var page = await _pages.GetNodeByIdAsync(pageNodeId);
            if (page is null) return;

            var token = await _tokens.MintAsync(
                subscriber.Id, SubscriberTokenScope.UnsubscribePage,
                pageNodeId: pageNodeId, cancellationToken: cancellationToken);

            await _mailer.SendPageFollowWelcomeAsync(
                subscriber.EmailNormalised, page.Title, page.Path, EmailLinkRedaction.UnsubscribePath(token),
                cancellationToken);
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
