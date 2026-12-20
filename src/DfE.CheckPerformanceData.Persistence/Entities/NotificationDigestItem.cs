namespace DfE.CheckPerformanceData.Persistence.Entities;

// One page change held back for a person who asked for a daily or weekly summary. It is written
// when the page-change send is queued and read when the summary is built.
//
// The page subscription and the page-change send both own the row: deleting either deletes it.
// So when a person stops following the page, uses an unsubscribe link or is erased, the pending
// item goes with the follow and no code has to remember it. Once the summary is built the item
// points at that summary's recipient row, and the recipient purge removes it with that row.
public sealed class NotificationDigestItem
{
    public Guid Id { get; set; }

    /// <summary>The page-change send that held this change back.</summary>
    public Guid NotificationSendId { get; set; }
    public NotificationSend NotificationSend { get; set; } = null!;

    public Guid PageSubscriptionId { get; set; }
    public PageSubscription PageSubscription { get; set; } = null!;

    /// <summary>The summary email's recipient row once this item is gathered. Null until then.</summary>
    public Guid? DigestRecipientId { get; set; }
    public NotificationSendRecipient? DigestRecipient { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
