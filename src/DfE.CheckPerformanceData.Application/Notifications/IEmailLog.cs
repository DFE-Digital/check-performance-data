namespace DfE.CheckPerformanceData.Application.Notifications;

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
    /// Otherwise the instant the claim wrote, which identifies this claim to
    /// <see cref="ReleaseResendClaimAsync"/>.
    /// </summary>
    Task<DateTime?> TryClaimResendAsync(Guid id, string by, CancellationToken ct = default);

    /// <summary>
    /// Gives back a claim taken by <see cref="TryClaimResendAsync"/> when nothing was sent, so no
    /// cooldown sticks. Puts back the values the row held before the claim. Changes the row only
    /// while this claim still holds it: <paramref name="by"/> and <paramref name="claimedAtUtc"/>
    /// must both match. A late release of an earlier claim then cannot undo a newer one.
    /// </summary>
    Task<bool> ReleaseResendClaimAsync(
        Guid id, string by, DateTime claimedAtUtc, DateTime? previousResentAtUtc, string? previousResentBy,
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
