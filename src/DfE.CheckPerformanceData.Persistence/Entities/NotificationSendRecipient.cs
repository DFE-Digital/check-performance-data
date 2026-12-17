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

    // Nullable so deleting a subscriber (an erasure request, or any future retention job) can
    // anonymise this row instead of taking it with them — see the FK's ON DELETE SET NULL. A row
    // with no subscriber carries no personal data: there is no separate stored address on this
    // entity, and its Notify message id resolves to one only inside Notify's own short retention.
    public Guid? SubscriberId { get; set; }
    public Subscriber? Subscriber { get; set; }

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
    /// A new random value at each claim. A worker owns the row only while the row is Sending with
    /// the value its own claim returned. The attempt count cannot do this, because it goes down
    /// as well as up.
    /// </summary>
    public Guid? ClaimToken { get; set; }

    /// <summary>
    /// When this row may next be claimed. Used to back a failed attempt off rather than have the
    /// job spin on it.
    /// </summary>
    public DateTime? NextAttemptAtUtc { get; set; }

    /// <summary>
    /// The client reference of the last attempt that GOV.UK Notify gave no clear answer to: a
    /// timeout, a network error or a 5xx. Notify may have sent that email. While this is set, the
    /// next attempt asks Notify for the email before it sends. Only a sent row clears it.
    /// </summary>
    public string? UnconfirmedClientReference { get; set; }

    /// <summary>
    /// When the first attempt that did not get through happened: GOV.UK Notify was unavailable,
    /// or a worker stopped while it held the row. The time budget for retries starts here. Null
    /// while no attempt has failed in this way.
    /// </summary>
    public DateTime? FirstFailedAtUtc { get; set; }

    /// <summary>
    /// The normalised address this row is sent to. Each claim writes the subscriber's address now,
    /// except that an attempt that may find an earlier one at Notify keeps the earlier address for
    /// the lookup, and a summary keeps the address it was gathered for. So a sign-in that moves the
    /// subscriber to a new address does not change the address the lookup asks about. A summary
    /// whose subscriber moved is not sent: it is Skipped as AddressChanged, which clears this
    /// address. Personal data: erasure clears it, except on a row a live worker
    /// still holds, which the settle pass clears once its lease has passed.
    /// </summary>
    public string? SentToEmail { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }

    /// <summary>True when this row's Sent state came from the console fake rather than a real
    /// GOV.UK Notify send — set on sending it, never inferred afterwards, so delivery-status
    /// routing and the statistics dashboard can tell a real delivery from a logged one.</summary>
    public bool Mocked { get; set; }
}
