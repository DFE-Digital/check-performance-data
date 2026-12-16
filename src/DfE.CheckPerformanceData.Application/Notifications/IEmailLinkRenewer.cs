namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Gives a resend from the email log fresh links. The log keeps no live token: each confirm,
/// preferences and unsubscribe link is stored with its token masked. A resend that needs such a
/// link gets a new token by the rules of the first send, or it is refused. A page-change email and
/// a welcome email get new page and preferences tokens. A confirmation gets a new confirm token for
/// the same sign-up while that sign-up waits for its click.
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
    /// Call it only after the row is claimed: it writes the new tokens.
    /// </summary>
    Task<EmailLogEntryView?> RenewAsync(EmailLogEntryView entry, CancellationToken ct = default);

    /// <summary>
    /// Records on the confirm token in <paramref name="renewed"/> whether the resent email went, as
    /// a first confirmation does. A repeat sign-up request reads it to decide whether to send a
    /// fresh link. Does nothing for a row that holds no confirm link.
    /// </summary>
    Task RecordResendOutcomeAsync(EmailLogEntryView renewed, EmailLogOutcome outcome, CancellationToken ct = default);
}
