namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Why the outbox pauses. Each reason has its own length.</summary>
public enum OutboxPauseReason
{
    /// <summary>GOV.UK Notify gave several service-wide failures in a row.</summary>
    NotifyUnavailable,

    /// <summary>GOV.UK Notify refused the API key.</summary>
    KeyRejected
}
