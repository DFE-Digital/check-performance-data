using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The one rule for when a send is finished: no recipient row waits to be sent or is being sent,
// and no change that the send held for a summary waits to be gathered. The outbox, the summary
// job and the erasure each pick the sends to check. Stopping a send uses its own rule.
internal static class SendCompletion
{
    internal static IQueryable<NotificationSend> Drained(IPortalDbContext dbContext, IQueryable<NotificationSend> sends) =>
        sends.Where(s => s.CompletedAtUtc == null
            && !s.Recipients.Any(r => r.Status == "Pending" || r.Status == "Sending")
            && !dbContext.NotificationDigestItems.Any(i => i.NotificationSendId == s.Id && i.DigestRecipientId == null));

    // Stamps every drained send among the given sends as finished, in one statement.
    internal static Task<int> CompleteDrainedAsync(
        IPortalDbContext dbContext, IQueryable<NotificationSend> sends, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        Drained(dbContext, sends)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CompletedAtUtc, nowUtc), cancellationToken);
}
