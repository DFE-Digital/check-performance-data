namespace DfE.CheckPerformanceData.Persistence.Entities;

// One decision to email an audience: who triggered it, what about, and how it went.
//
// Written inside the transaction that publishes the page, together with one recipient row per
// person. That is what makes the fan-out durable: the existing in-process channel dispatcher is
// fire-and-forget, so a pod restart part-way through would drop the remainder silently and leave no
// record of who had been reached.
public sealed class NotificationSend
{
    public Guid Id { get; set; }

    /// <summary>What this send is about: one of <c>NotificationSendKinds</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The page whose publication triggered it.</summary>
    public Guid? PageNodeId { get; set; }

    /// <summary>
    /// The mailing list a welcome send is about. No foreign key: lists are soft-deleted and the
    /// send history must outlive them.
    /// </summary>
    public Guid? MailingListId { get; set; }

    /// <summary>
    /// The page version that this send announces. A unique index lets only one send that was not
    /// stopped exist for each version, so a second submit cannot email everybody again. Null for
    /// a page with no versions. No foreign key: the history stays when a version is deleted.
    /// </summary>
    public Guid? PageNodeVersionId { get; set; }

    /// <summary>The template version actually rendered, so the audit survives a later reword.</summary>
    public Guid? EmailTemplateVersionId { get; set; }

    /// <summary>
    /// The rule that authorised this send, copied so the history survives the rule being edited or
    /// deleted. Null for sends queued before rules existed.
    /// </summary>
    public string? RuleKey { get; set; }

    /// <summary>Copied at send time; the page may be renamed or deleted afterwards.</summary>
    public string Subject { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }

    /// <summary>Recipient count at the moment the send was created. The figure the editor saw.</summary>
    public int RecipientCount { get; set; }

    /// <summary>
    /// Set when somebody stops a send that has not finished draining. Recipients already sent
    /// cannot be recalled — the point is to stop the rest.
    /// </summary>
    public DateTime? CancelledAtUtc { get; set; }
    public string? CancelledBy { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    // When the retention purge deleted the recipient rows of this send. Null while the rows remain.
    public DateTime? RecipientsPurgedAtUtc { get; set; }

    /// <summary>
    /// When this send is next due a delivery-status poll. Null means due now. Also doubles as the
    /// reconciler's lease, so two worker replicas cannot poll the same send at once.
    /// </summary>
    public DateTime? DeliveryNextCheckAtUtc { get; set; }

    /// <summary>
    /// Set once every recipient has a terminal delivery status, has aged past Notify's retention
    /// window, or the send itself is old enough to give up on. Non-null means this send is never
    /// polled again.
    /// </summary>
    public DateTime? DeliveryReconciledAtUtc { get; set; }

    public ICollection<NotificationSendRecipient> Recipients { get; set; } = [];
}
