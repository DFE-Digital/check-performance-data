using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// One recipient row of a send. Id is null for a new id, or the id the caller already uses.
internal sealed record QueuedRecipient(
    Guid SubscriberId, string Status, string? SkipReason = null, Guid? Id = null, string? SentToEmail = null);

// The rows that queue one send: the send, one row for each recipient and the "Queue" audit entry.
// Every row takes the send's time, and the audit entry takes the send's actor, so the outbox, the
// summary job and the list welcome cannot write them differently. Create adds nothing to a
// context: each caller adds and saves the rows in its own transaction.
internal sealed record QueuedSendRows(
    NotificationSend Send, IReadOnlyList<NotificationSendRecipient> Recipients, AuditEntry Audit)
{
    internal static QueuedSendRows Create(
        NotificationSend send, IEnumerable<QueuedRecipient> recipients, object auditValues)
    {
        var rows = recipients
            .Select(r => new NotificationSendRecipient
            {
                Id = r.Id ?? Guid.NewGuid(),
                NotificationSendId = send.Id,
                SubscriberId = r.SubscriberId,
                Status = r.Status,
                SkipReason = r.SkipReason,
                SentToEmail = r.SentToEmail,
                CreatedAtUtc = send.CreatedAtUtc
            })
            .ToList();

        var audit = new AuditEntry
        {
            EntityType = "NotificationSend",
            EntityId = send.Id.ToString(),
            Action = "Queue",
            NewValues = JsonSerializer.Serialize(auditValues),
            Timestamp = send.CreatedAtUtc,
            UserId = send.CreatedBy
        };

        return new QueuedSendRows(send, rows, audit);
    }

    internal void AddTo(IPortalDbContext dbContext)
    {
        dbContext.NotificationSends.Add(Send);
        dbContext.NotificationSendRecipients.AddRange(Recipients);
        dbContext.AuditEntries.Add(Audit);
    }
}
