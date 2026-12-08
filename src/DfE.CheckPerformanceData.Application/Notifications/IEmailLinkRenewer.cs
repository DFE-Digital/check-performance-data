namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Gives a resend from the email log fresh links. The log keeps no live token: each confirm,
/// preferences and unsubscribe link is stored with its token masked. A resend that needs such a
/// link gets a new token from the token service, or it is refused.
/// </summary>
public interface IEmailLinkRenewer
{
    /// <summary>
    /// Null when the row holds no masked link, or when fresh links can be made for it. Otherwise
    /// one sentence for the admin that says why the email cannot be sent again. Writes nothing.
    /// </summary>
    Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default);

    /// <summary>
    /// The row with a fresh token in each masked link, or the row as it is when it holds none. Null
    /// when fresh links cannot be made, for example because the person stopped following the page.
    /// </summary>
    Task<EmailLogEntryView?> RenewAsync(EmailLogEntryView entry, CancellationToken ct = default);
}
