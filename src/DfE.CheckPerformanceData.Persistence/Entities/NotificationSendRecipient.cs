namespace DfE.CheckPerformanceData.Persistence.Entities;

// One person on one send: the outbox row and the audit row in one.
//
// Two tables would mean writing the audit from the same job that is draining the queue, and losing
// the audit for exactly the rows whose send crashed. Keeping the state on the row being claimed
// means the record of what happened is written by the same statement that records it happening.
public sealed class NotificationSendRecipient
{
    public Guid Id { get; set; }

    public Guid NotificationSendId { get; set; }
    public NotificationSend NotificationSend { get; set; } = null!;

    public Guid SubscriberId { get; set; }
    public Subscriber Subscriber { get; set; } = null!;

    /// <summary>Pending, Sending, Sent, Skipped or Failed.</summary>
    public string Status { get; set; } = "Pending";

    /// <summary>Why a recipient was skipped — suppressed, unconfirmed, or a duplicate address.</summary>
    public string? SkipReason { get; set; }

    /// <summary>Notify's id for the message, once accepted. The join key for delivery reconciliation.</summary>
    public string? NotifyMessageId { get; set; }

    /// <summary>Notify's last reported delivery state.</summary>
    public string? DeliveryStatus { get; set; }

    /// <summary>
    /// When Notify says the message reached this terminal state, falling back to the time this row
    /// was reconciled when Notify gives no <c>completedAt</c>.
    /// </summary>
    public DateTime? DeliveryStatusAtUtc { get; set; }

    public int Attempts { get; set; }
    public string? LastError { get; set; }

    /// <summary>
    /// When a worker last claimed this row. Tells a dead worker's row (claimed long ago, still
    /// Sending) from a live one's, and — across both replicas — how many rows were handed to
    /// Notify in the last sixty seconds.
    /// </summary>
    public DateTime? ClaimedAtUtc { get; set; }

    /// <summary>
    /// When this row may next be claimed. Used to back a failed attempt off rather than have the
    /// job spin on it.
    /// </summary>
    public DateTime? NextAttemptAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }

    /// <summary>True when this row's Sent state came from the console fake rather than a real
    /// GOV.UK Notify send — set on sending it, never inferred afterwards, so delivery-status
    /// routing and the statistics dashboard can tell a real delivery from a logged one.</summary>
    public bool Mocked { get; set; }
}
