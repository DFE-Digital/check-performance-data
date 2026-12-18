using System.Linq.Expressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Ends the confirm links that are still live for an address. Once the address has confirmed, or has
/// unsubscribed, an older emailed link must not be able to join them to something again.
/// </summary>
internal static class ConfirmLinkRevoker
{
    private static readonly string ConfirmScope = nameof(SubscriberTokenScope.ConfirmAddress);

    /// <summary>
    /// Revokes every unused, unrevoked ConfirmAddress token for the address that names the given list
    /// or page, and clears the names and the source page parked on it. Pass neither target to revoke
    /// them for every list and page. <paramref name="exceptTokenId"/> keeps the token that is being
    /// used right now.
    /// Returns how many tokens were revoked.
    /// </summary>
    public static Task<int> RevokeAsync(
        IPortalDbContext dbContext, string emailNormalised, Guid? mailingListId, Guid? pageNodeId,
        Guid? exceptTokenId, CancellationToken cancellationToken, TimeProvider? clock = null) =>
        RevokeAsync(dbContext, t => t.Subscriber.EmailNormalised == emailNormalised,
            mailingListId, pageNodeId, exceptTokenId, cancellationToken, clock: clock);

    /// <summary>As above, for every address in <paramref name="emailsNormalised"/>.</summary>
    public static Task<int> RevokeAsync(
        IPortalDbContext dbContext, IQueryable<string> emailsNormalised, Guid? mailingListId, Guid? pageNodeId,
        Guid? exceptTokenId, CancellationToken cancellationToken, bool pagesOnly = false,
        TimeProvider? clock = null) =>
        RevokeAsync(dbContext, t => emailsNormalised.Contains(t.Subscriber.EmailNormalised),
            mailingListId, pageNodeId, exceptTokenId, cancellationToken, pagesOnly, clock);

    private static Task<int> RevokeAsync(
        IPortalDbContext dbContext, Expression<Func<SubscriberToken, bool>> forAddress,
        Guid? mailingListId, Guid? pageNodeId, Guid? exceptTokenId, CancellationToken cancellationToken,
        bool pagesOnly = false,
        TimeProvider? clock = null)
    {
        var all = mailingListId is null && pageNodeId is null;
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return dbContext.SubscriberTokens
            .Where(forAddress)
            .Where(t => t.Scope == ConfirmScope
                && t.RevokedAtUtc == null && t.UsedAtUtc == null
                && (exceptTokenId == null || t.Id != exceptTokenId)
                && (!pagesOnly || t.PageNodeId != null)
                && (all
                    || (mailingListId != null && t.MailingListId == mailingListId)
                    || (pageNodeId != null && t.PageNodeId == pageNodeId)))
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.PendingFirstName, (string?)null)
                .SetProperty(t => t.PendingLastName, (string?)null)
                .SetProperty(t => t.PendingSourcePageNodeId, (Guid?)null), cancellationToken);
    }
}
