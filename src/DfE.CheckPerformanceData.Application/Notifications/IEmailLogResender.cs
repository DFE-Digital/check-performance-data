namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Tries again to send an email the log shows did not go, using the configuration as it is NOW —
/// usually the reason it did not go in the first place was something missing that has since been
/// set. The new attempt is recorded as a new row like any other send. A resend is refused for a
/// suppressed address, for a page email to a person who no longer follows the page, and over the
/// test-send rate limits. The original row is claimed and marked as resent by <c>resentBy</c>
/// before the send, so a double click sends one email. The row can be resent again after
/// <see cref="IEmailLog.ResendCooldown"/>.
/// </summary>
public interface IEmailLogResender
{
    Task<EmailLogResendResult> ResendAsync(Guid id, string? resentBy, CancellationToken ct = default);
}
