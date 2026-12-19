using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Counts, for each send, the held changes that no summary has taken yet. A held recipient row keeps
// its skip reason after the gather, so the row alone cannot tell waiting from done: the digest item
// can. The send history and the statistics page both read this, so they agree on progress.
internal static class HeldChangesWaiting
{
    public static async Task<Dictionary<Guid, int>> CountBySendAsync(
        IPortalDbContext dbContext, IReadOnlyCollection<Guid> sendIds, CancellationToken cancellationToken)
    {
        if (sendIds.Count == 0) return [];

        return await dbContext.NotificationDigestItems
            .Where(i => sendIds.Contains(i.NotificationSendId) && i.DigestRecipientId == null)
            .GroupBy(i => i.NotificationSendId)
            .Select(g => new { SendId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SendId, x => x.Count, cancellationToken);
    }
}
