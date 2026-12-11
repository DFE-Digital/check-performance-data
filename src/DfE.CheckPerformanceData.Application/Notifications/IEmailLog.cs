namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened to one attempt to send an email.</summary>
public enum EmailLogOutcome
{
    /// <summary>GOV.UK Notify accepted it.</summary>
    Sent,

    /// <summary>Deliberately not sent: a mocked channel, sending switched off, no key, no template
    /// id, or a template that rejected a link.</summary>
    NotSent,

    /// <summary>Notify, or the network on the way to it, returned an error.</summary>
    Failed
}

/// <summary>Which part of the service tried to send the email.</summary>
public enum EmailLogSource
{
    /// <summary>The notifications module: list confirmations, page-change emails, test sends.</summary>
    Module,

    /// <summary>The submission journeys: confirmations to schools and the operational alerts.</summary>
    Journey
}

/// <summary>
/// One attempt to send an email, as a sender reports it. <paramref name="Personalisation"/> is
/// exactly what was (or would have been) handed to Notify, so a resend can rebuild the same email.
/// <paramref name="OutcomeDetail"/> is the reason a row was not sent, or the error a failed one got
/// back; it must never carry an API key. <paramref name="SentBy"/> is who caused the send; when it is
/// null the log uses <see cref="EmailLogSentByScope.Current"/>, and an email nobody asked for
/// (a list confirmation, a journey email) stays null.
/// </summary>
public sealed record EmailLogRecord(
    EmailLogSource Source,
    string TemplateKey,
    string Recipient,
    string Subject,
    string? TemplateId,
    IReadOnlyDictionary<string, object?> Personalisation,
    string? ClientReference,
    string? UnsubscribeUrl,
    EmailLogOutcome Outcome,
    string? OutcomeDetail,
    string? NotifyMessageId,
    string? SentBy = null);

/// <summary>One row of the email log: everything recorded about the attempt, plus whether somebody
/// has since resent it. Personalisation values come back as the text that was stored.</summary>
public sealed record EmailLogEntryView
{
    public required Guid Id { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public required EmailLogSource Source { get; init; }
    public required string TemplateKey { get; init; }
    public required string Recipient { get; init; }
    public required string Subject { get; init; }
    public string? TemplateId { get; init; }
    public required IReadOnlyDictionary<string, string?> Personalisation { get; init; }
    public string? ClientReference { get; init; }
    public string? UnsubscribeUrl { get; init; }
    public required EmailLogOutcome Outcome { get; init; }
    public string? OutcomeDetail { get; init; }
    public string? NotifyMessageId { get; init; }
    public DateTime? ResentAtUtc { get; init; }
    public string? ResentBy { get; init; }

    /// <summary>Who caused the send, as stored: the admin's sign-in name or id. Null for an email
    /// the service sent on its own. Mask it with <see cref="RecipientMask.MaskIdentity"/> to show it.</summary>
    public string? SentBy { get; init; }

    /// <summary>What Notify reported for the message: a status from <see cref="NotifyDeliveryStatus"/>.
    /// Null until it is known.</summary>
    public string? DeliveryStatus { get; init; }

    /// <summary>Set on the row a resend wrote: the entry that was resent. Null for a first send, and
    /// for a resend whose original has since been deleted.</summary>
    public Guid? ResendOfId { get; init; }

    /// <summary>Any entry is offered for resend, whether or not it went the first time. The resend
    /// itself decides: whether the log holds enough to rebuild it, the suppression, follow and rate
    /// limit checks, and the cooldown after the last resend.</summary>
    public bool CanBeResent => true;
}

public sealed record EmailLogPage(IReadOnlyList<EmailLogEntryView> Entries, int Total);

/// <summary>
/// The record of every email the service has tried to send, by any route, whether or not it went.
///
/// <see cref="RecordAsync"/> writes through its own database context, never the caller's: senders
/// run inside other units of work (the outbox drains inside a transaction) and from singletons, and
/// logging an email must neither save nor roll back someone else's changes. It never throws — a
/// log that could not be written is a warning, not a reason to fail the send it describes.
/// </summary>
public interface IEmailLog
{
    Task RecordAsync(EmailLogRecord record, CancellationToken ct = default);

    /// <summary>Newest first. A null <paramref name="outcome"/> lists every row. A non-blank
    /// <paramref name="search"/> keeps rows whose recipient, subject or personalisation contains it,
    /// ignoring case; its wildcard characters match themselves.</summary>
    Task<EmailLogPage> ListAsync(
        int page, int pageSize, EmailLogOutcome? outcome, string? search, CancellationToken ct = default);

    Task<EmailLogEntryView?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>True when a row was deleted; false when there was no such row.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>How long a resend claim holds a row. A second resend inside it is refused, so a
    /// double click sends one email. After it, the row can be resent again.</summary>
    static readonly TimeSpan ResendCooldown = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Claims the row for a resend and stamps it as resent by <paramref name="by"/>, before anything
    /// is sent. One conditional update decides, so two requests at once cannot both win. False when
    /// there is no such row, or when the row was resent less than <see cref="ResendCooldown"/> ago.
    /// </summary>
    Task<bool> TryClaimResendAsync(Guid id, string by, CancellationToken ct = default);

    /// <summary>
    /// Gives back a claim taken by <see cref="TryClaimResendAsync"/> when nothing was sent, so no
    /// cooldown sticks. Puts back the values the row held before the claim. Changes the row only
    /// while <paramref name="by"/> still holds the claim.
    /// </summary>
    Task<bool> ReleaseResendClaimAsync(
        Guid id, string by, DateTime? previousResentAtUtc, string? previousResentBy,
        CancellationToken ct = default);

    /// <summary>
    /// Records that GOV.UK Notify has an email that an attempt reported as failed. Sets the newest
    /// failed row for this client reference and recipient to sent, with Notify's message id.
    /// Returns false when there is no such row.
    /// </summary>
    Task<bool> MarkFoundSentAsync(
        string clientReference, string recipient, string notifyMessageId, CancellationToken ct = default);

    /// <summary>Deletes every row sent to this address, ignoring case. Returns how many went.</summary>
    Task<int> DeleteForRecipientAsync(string email, CancellationToken ct = default);

    /// <summary>Deletes every row created before <paramref name="cutoffUtc"/>. Returns how many went.</summary>
    Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken ct = default);
}
