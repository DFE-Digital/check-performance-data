using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one rule for an email that is waiting in the outbox: a recipient row that is pending or
/// being sent, of a send that nobody stopped. The sending switch page shows how many there are,
/// and the worker's backlog health check counts the same rows, so the two cannot disagree.
/// </summary>
public static class OutboxBacklog
{
    public static IQueryable<NotificationSendRecipient> Waiting(IQueryable<NotificationSendRecipient> rows) =>
        rows.Where(r => (r.Status == "Pending" || r.Status == "Sending")
            && r.NotificationSend.CancelledAtUtc == null);
}
