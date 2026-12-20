namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What one more attempt at an email did. The attempt is in the email log as a row of its own, so
/// this is what the person who asked for it is told straight away: <paramref name="Detail"/> is why
/// it was not sent, or the error it got; <paramref name="NotifyMessageId"/> is set when it went.
/// </summary>
/// <remarks><paramref name="MayHaveGone"/> is true for a failed attempt that may still have reached
/// GOV.UK Notify (a 5xx, a timeout or a network error). False for a 4xx refusal.</remarks>
public sealed record EmailResendResult(
    EmailLogOutcome Outcome, string? Detail, string? NotifyMessageId = null, bool MayHaveGone = false);
