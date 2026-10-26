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

    /// <summary>The row was sent, has already been resent, or cannot be rebuilt. Nothing was
    /// attempted.</summary>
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
/// set. The new attempt is recorded as a new row like any other send, and the original row is
/// marked as resent by <c>resentBy</c> whatever happened, so the same email cannot be sent twice
/// from the same row.
/// </summary>
public interface IEmailLogResender
{
    Task<EmailLogResendResult> ResendAsync(Guid id, string? resentBy, CancellationToken ct = default);
}
