namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One claimed recipient, with everything needed to send without another query.</summary>
public sealed record ClaimedRecipient
{
    public required Guid RecipientId { get; init; }
    public required Guid SendId { get; init; }
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }

    /// <summary>The template version to render, so a reword mid-send cannot change the words.</summary>
    public Guid? EmailTemplateVersionId { get; init; }

    public Guid? PageNodeId { get; init; }

    /// <summary>The mailing list of a list send, or null for any other kind.</summary>
    public Guid? MailingListId { get; init; }

    /// <summary>The kind of the send, which picks the code that builds the email.</summary>
    public required string Kind { get; init; }

    /// <summary>Who started the send, so the email log can say who it was sent by.</summary>
    public string? SentBy { get; init; }

    public required int Attempts { get; init; }

    /// <summary>
    /// The value this claim wrote on the row. Every later write for the row checks it, so a
    /// worker that lost the row to another claim changes nothing.
    /// </summary>
    public Guid ClaimToken { get; init; }

    /// <summary>
    /// True when the subscriber has a DfE Sign-in account. A follower with none gets a link to a
    /// preferences page of their own in place of the signed-in settings page.
    /// </summary>
    public bool SignedIn { get; init; } = true;

    /// <summary>
    /// Whether the subscriber is suppressed as of the claim, not as of the enqueue. A bounce
    /// recorded against an earlier send can land in the gap between the two.
    /// </summary>
    public bool Suppressed { get; init; }

    /// <summary>
    /// Whether the address still follows the page, or still belongs to the mailing list of a list
    /// send, as of the claim. A person can leave after the rows of a send are written. Any confirmed subscriber row for the address
    /// counts, because the audience is built per address.
    /// </summary>
    public bool StillFollowing { get; init; } = true;

    /// <summary>
    /// True for a daily or weekly summary whose subscriber now has another address than the one
    /// the summary was gathered for. The drain skips the row as
    /// <see cref="NotificationRecipientStates.AddressChanged"/>: the old mailbox may belong to
    /// someone else now, and the summary's pages were gathered for it.
    /// </summary>
    public bool AddressChanged { get; init; }

    /// <summary>
    /// The client reference of an earlier attempt that GOV.UK Notify gave no clear answer to: a
    /// timeout, a network error or a 5xx. Notify may have sent that email. While this is set, the
    /// drain asks Notify for it before it sends again.
    /// </summary>
    public string? UnconfirmedClientReference { get; init; }

    /// <summary>
    /// True when the claim took the row back from a worker whose lease expired. That worker may
    /// have given the email to GOV.UK Notify before it stopped, so the drain asks Notify first.
    /// </summary>
    public bool Reclaimed { get; init; }

    /// <summary>
    /// When the first attempt that did not get through happened, or null. The time budget for
    /// retries starts here.
    /// </summary>
    public DateTime? FirstFailedAtUtc { get; init; }

    /// <summary>
    /// True when this claim takes the row past the attempt ceiling: workers stopped or failed on
    /// it too many times. The drain asks GOV.UK Notify for the email and never sends it again.
    /// </summary>
    public bool AtCeiling { get; init; }

    /// <summary>
    /// True when the time budget for retries ran out before this claim. An earlier attempt may
    /// have gone, so the drain asks GOV.UK Notify for the email and never sends it again.
    /// </summary>
    public bool TimeBudgetSpent { get; init; }

    /// <summary>
    /// True when the first failed attempt is older than GOV.UK Notify keeps an email. A "not
    /// found" answer is then no proof that the email was never sent.
    /// </summary>
    public bool PastNotifyRetention { get; init; }
}
