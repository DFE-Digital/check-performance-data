using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The rows that queue a send. Every row takes the send's time, and the audit entry takes the
/// send's actor, so the outbox, the summary job and the list welcome cannot write them differently.
/// No database: the factory adds nothing to a context.
/// </summary>
public sealed class QueuedSendRowsTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    private static NotificationSend Send(string? createdBy) => new()
    {
        Id = Guid.NewGuid(), Kind = NotificationSendKinds.PageChanged, Subject = "Page updated",
        CreatedAtUtc = Now, CreatedBy = createdBy, RecipientCount = 2
    };

    [Fact]
    public void EveryRow_TakesTheSendsIdAndTime_InTheOrderGiven()
    {
        var send = Send("editor");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var fixedRowId = Guid.NewGuid();

        var rows = QueuedSendRows.Create(send,
            [
                new QueuedRecipient(first, "Pending"),
                new QueuedRecipient(second, "Skipped", NotificationRecipientStates.HeldForDigest, fixedRowId)
            ],
            new { sendId = send.Id });

        Assert.Same(send, rows.Send);
        Assert.Equal([first, second], rows.Recipients.Select(r => r.SubscriberId));
        Assert.All(rows.Recipients, r =>
        {
            Assert.Equal(send.Id, r.NotificationSendId);
            Assert.Equal(Now, r.CreatedAtUtc);
            Assert.NotEqual(Guid.Empty, r.Id);
        });
        Assert.Equal("Pending", rows.Recipients[0].Status);
        Assert.Null(rows.Recipients[0].SkipReason);
        Assert.Equal(fixedRowId, rows.Recipients[1].Id);
        Assert.Equal(NotificationRecipientStates.HeldForDigest, rows.Recipients[1].SkipReason);
    }

    [Theory]
    [InlineData("editor")]
    [InlineData(null)]
    public void TheAuditEntry_RecordsTheQueue_WithTheSendsActorAndTime(string? actor)
    {
        var send = Send(actor);

        var rows = QueuedSendRows.Create(send, [], new { sendId = send.Id, recipientCount = 2 });

        Assert.Equal("NotificationSend", rows.Audit.EntityType);
        Assert.Equal(send.Id.ToString(), rows.Audit.EntityId);
        Assert.Equal("Queue", rows.Audit.Action);
        Assert.Equal(Now, rows.Audit.Timestamp);
        Assert.Equal(actor, rows.Audit.UserId);
        Assert.Equal(JsonSerializer.Serialize(new { sendId = send.Id, recipientCount = 2 }), rows.Audit.NewValues);
    }
}
