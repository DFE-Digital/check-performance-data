namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides whether an admin may send a row of the email log again, before anything is sent. A
/// resend obeys the same rules as a first send: it never goes to a suppressed address, never
/// sends a page email to a person who stopped following that page, and spends the same allowance
/// as a test send.
/// </summary>
public interface IEmailResendGuard
{
    /// <summary>
    /// Null when the resend may go. Otherwise one sentence for the admin that says why it may not.
    /// The rate limits are keyed on the signed-in admin's user id, the same key the test-send forms
    /// use. A request with no user id is refused, so it never shares one allowance with others.
    /// </summary>
    Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default);

    /// <summary>
    /// Gives back the test-send allowance that <see cref="RefuseAsync"/> took for
    /// <paramref name="entry"/>, for a resend that then sent nothing. Does nothing when the check
    /// refused the entry or took nothing for it, and nothing the second time.
    /// </summary>
    Task GiveBackAsync(EmailLogEntryView entry);

    /// <summary>
    /// Records a resend that GOV.UK Notify accepted. When the row came from a send, and that send's
    /// row for this address failed, the send's row becomes sent with the new message id. "Retry
    /// failed" then does not send the email a second time, and the delivery status of the resend
    /// is checked with the rest of the send. True when a send's row changed.
    /// </summary>
    Task<bool> RecordResentAsync(EmailLogEntryView entry, string notifyMessageId, CancellationToken ct = default);

    /// <summary>
    /// Records a failed resend that may have reached GOV.UK Notify (a 5xx or a timeout). When the
    /// row came from a send, and that send's row for this address failed, the row keeps the send id
    /// as its client reference. "Retry failed" then asks Notify about the email before it sends.
    /// True when a send's row changed.
    /// </summary>
    Task<bool> RecordMayHaveGoneAsync(EmailLogEntryView entry, CancellationToken ct = default);
}
