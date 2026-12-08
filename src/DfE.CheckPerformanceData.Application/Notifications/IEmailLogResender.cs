namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What one more attempt at an email did. The attempt is in the email log as a row of its own, so
/// this is what the person who asked for it is told straight away: <paramref name="Detail"/> is why
/// it was not sent, or the error it got; <paramref name="NotifyMessageId"/> is set when it went.
/// </summary>
public sealed record EmailResendResult(EmailLogOutcome Outcome, string? Detail, string? NotifyMessageId = null);

public enum EmailLogResendStatus
{
    /// <summary>GOV.UK Notify accepted the new attempt.</summary>
    Sent,

    /// <summary>The new attempt was deliberately not sent; the detail says why.</summary>
    NotSent,

    /// <summary>The new attempt got an error back; the detail carries it.</summary>
    Failed,

    /// <summary>There is no such row in the email log. Nothing was attempted.</summary>
    NotFound,

    /// <summary>The row cannot be rebuilt, a check refused the resend (the detail says which), or
    /// the row was resent moments ago. Nothing was attempted.</summary>
    NotResendable
}

/// <summary>The answer to "resend this row of the email log".</summary>
public sealed record EmailLogResendResult(EmailLogResendStatus Status, string? Detail, string? NotifyMessageId = null)
{
    public static EmailLogResendResult From(EmailResendResult attempt) => new(
        attempt.Outcome switch
        {
            EmailLogOutcome.Sent => EmailLogResendStatus.Sent,
            EmailLogOutcome.NotSent => EmailLogResendStatus.NotSent,
            _ => EmailLogResendStatus.Failed
        },
        attempt.Detail,
        attempt.NotifyMessageId);
}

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
