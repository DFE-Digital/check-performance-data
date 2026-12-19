namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides at send time whether a queued confirmation is still wanted. An email can wait in the
/// queue while an admin erases the address, or the link is revoked or used.
/// </summary>
public interface ISignupConfirmationGate
{
    /// <summary>
    /// True only when the confirm token still works (it exists, and is unused, not revoked and not
    /// expired) and the address is not suppressed.
    /// </summary>
    Task<bool> IsStillWantedAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);

    /// <summary>
    /// Records that the email went, on its confirm token. A repeat request then keeps this link and
    /// sends nothing.
    /// </summary>
    Task RecordSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);

    /// <summary>
    /// Records on the confirm token that its send failed or threw. A repeat request then sends a
    /// fresh link. The link keeps working: a send that timed out can still have reached the inbox,
    /// and an admin can resend the email from the log.
    /// </summary>
    Task RecordNotSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);
}
