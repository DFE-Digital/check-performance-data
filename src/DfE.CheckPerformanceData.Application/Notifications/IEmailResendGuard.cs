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
}
