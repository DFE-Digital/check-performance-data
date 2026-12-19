namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened to one attempt to send an email.</summary>
public enum EmailLogOutcome
{
    /// <summary>GOV.UK Notify accepted it.</summary>
    Sent,

    /// <summary>Deliberately not sent: a mocked channel, sending switched off, no key, no template
    /// id, or a template that rejected a link.</summary>
    NotSent,

    /// <summary>Notify, or the network on the way to it, returned an error.</summary>
    Failed
}
