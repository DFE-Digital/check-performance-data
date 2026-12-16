namespace DfE.CheckPerformanceData.Application.Notifications;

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
