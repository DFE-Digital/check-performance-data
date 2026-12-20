namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What happened to one email the module sends straight away rather than through the outbox: a
/// sign-up confirmation or a page follow welcome. There is deliberately no "succeeded" here. A
/// mocked send is a success to the mailer but nobody got an email, so a caller that keeps a link
/// alive, or starts a cooldown, only because an email went must check for <see cref="Sent"/>.
/// </summary>
public enum DirectSendResult
{
    /// <summary>GOV.UK Notify accepted the email.</summary>
    Sent,

    /// <summary>Sending is off or no key is set, so the email was only written to the log.</summary>
    Mocked,

    /// <summary>The email certainly did not go: nothing to send, or Notify refused it with a 4xx.</summary>
    NotSent,

    /// <summary>The outcome is unknown: a timeout, a network error or a 5xx after Notify may have
    /// accepted the email.</summary>
    MayHaveGone
}
