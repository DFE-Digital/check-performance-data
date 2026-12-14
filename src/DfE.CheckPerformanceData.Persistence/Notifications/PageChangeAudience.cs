using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one query that decides who is mailed about a page change. Every caller that needs to know
/// how many people will be emailed — the enqueue itself, the editor's preview count, the drift
/// check, the recipient ceiling — reads through here, so none of them can disagree about what
/// "mailable" means or double-count an address two rows happen to share.
/// </summary>
internal static class PageChangeAudience
{
    // The eligibility rule itself, shared by both reads below so there is exactly one place that
    // decides who counts: confirmed, and not on a suppressed address (see AddressSuppression).
    private static IQueryable<PageSubscription> Eligible(IPortalDbContext dbContext, Guid pageNodeId) =>
        dbContext.PageSubscriptions
            .Where(s => s.PageNodeId == pageNodeId
                     && s.Subscriber.ConfirmedAtUtc != null
                     && !AddressSuppression.SuppressedEmails(dbContext).Contains(s.Subscriber.EmailNormalised));

    /// <summary>
    /// Confirmed followers of the page whose address is not suppressed (see AddressSuppression),
    /// one row per <c>PageSubscription</c>, before deduplication by address.
    /// </summary>
    public static async Task<IReadOnlyList<AudienceMember>> LoadAsync(
        IPortalDbContext dbContext, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        var rows = await Eligible(dbContext, pageNodeId)
            .Select(s => new
            {
                s.SubscriberId,
                PageSubscriptionId = s.Id,
                s.Subscriber.DigestCadence,
                s.Subscriber.EmailNormalised,
                SignedIn = s.Subscriber.UserSub != null,
                s.Subscriber.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new AudienceMember(
                r.SubscriberId, r.EmailNormalised, r.SignedIn, r.CreatedAtUtc, r.DigestCadence, r.PageSubscriptionId))
            .ToList();
    }

    /// <summary>The number of distinct inboxes a send to this page would reach — what the editor
    /// approves and what the outbox actually writes rows for.</summary>
    public static Task<int> CountAsync(
        IPortalDbContext dbContext, Guid pageNodeId, CancellationToken cancellationToken = default) =>
        Eligible(dbContext, pageNodeId)
            .Select(s => s.Subscriber.EmailNormalised)
            .Distinct()
            .CountAsync(cancellationToken);
}
