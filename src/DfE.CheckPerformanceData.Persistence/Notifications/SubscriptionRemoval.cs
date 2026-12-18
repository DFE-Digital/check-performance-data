using System.Linq.Expressions;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one way to stop a subscription: a person leaving, an unsubscribe link, the preferences page,
/// an administrator removing someone, or a list being deleted. Each removal also revokes the
/// confirm links still out for the same addresses and the same target. Left live, an older link
/// could join the address to the same thing again.
/// <para>
/// The caller tags the ledger. A caller that is not a person's own action sets
/// <c>cpd.subscription_change_source</c> in its transaction first. A merge and an erasure are not
/// "stopping" and do not come here.
/// </para>
/// </summary>
internal static class SubscriptionRemoval
{
    /// <summary>
    /// Removes the subscriptions of the subscribers that <paramref name="who"/> matches: one page,
    /// one list, or, with neither, every page and list. A deleted list's memberships are included,
    /// so a person can always leave. With <paramref name="pagesOnly"/> and neither target, every page
    /// follow goes and the mailing lists stay. Returns how many subscriptions were removed.
    /// </summary>
    public static async Task<int> RemoveAsync(
        IPortalDbContext dbContext, Expression<Func<Subscriber, bool>> who,
        Guid? pageNodeId, Guid? mailingListId, CancellationToken cancellationToken, bool pagesOnly = false,
        TimeProvider? clock = null)
    {
        // The page delete, the list delete and the link revoke are one unit. Inside a caller's
        // transaction this joins it. Otherwise it opens its own, so a failure part-way cannot leave
        // the page follows gone and the memberships kept. Only bulk statements run here, so a
        // retry of the delegate starts from nothing tracked.
        return await dbContext.ExecuteInTransactionAsync(
            () => RemoveInTransactionAsync(dbContext, who, pageNodeId, mailingListId, cancellationToken, pagesOnly, clock),
            cancellationToken);
    }

    private static async Task<int> RemoveInTransactionAsync(
        IPortalDbContext dbContext, Expression<Func<Subscriber, bool>> who,
        Guid? pageNodeId, Guid? mailingListId, CancellationToken cancellationToken, bool pagesOnly,
        TimeProvider? clock)
    {
        var all = pageNodeId is null && mailingListId is null;
        var subscriberIds = dbContext.Subscribers.Where(who).Select(s => s.Id);
        var removed = 0;

        // The links are revoked first. A confirm locks its link before it inserts a membership, so
        // a confirm in flight either finishes before the revoke (and its membership is deleted
        // below) or waits for it and finds the link revoked. Revoking last would let a confirm
        // insert after the delete and keep the membership.
        var addresses = dbContext.Subscribers.Where(who).Select(s => s.EmailNormalised);
        await ConfirmLinkRevoker.RevokeAsync(
            dbContext, addresses, mailingListId, pageNodeId, exceptTokenId: null, cancellationToken, pagesOnly, clock);

        if (all || pageNodeId is not null)
        {
            removed += await dbContext.PageSubscriptions
                .Where(s => (all || s.PageNodeId == pageNodeId) && subscriberIds.Contains(s.SubscriberId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        if ((all && !pagesOnly) || mailingListId is not null)
        {
            removed += await dbContext.ListSubscriptions.IgnoreQueryFilters()
                .Where(s => (all || s.MailingListId == mailingListId) && subscriberIds.Contains(s.SubscriberId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        return removed;
    }
}
