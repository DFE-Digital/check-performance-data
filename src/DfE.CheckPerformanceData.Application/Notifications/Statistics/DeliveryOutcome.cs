namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>
/// What happened to one email, for reporting. Six categories rather than Notify's own delivery
/// statuses: <see cref="NotAccepted"/> is Notify refusing the request outright (an outbox row with
/// no delivery status at all), which is not a delivery outcome and not the same thing as
/// <see cref="TechnicalFailure"/> — Notify's own term for a fault on its side.
/// </summary>
public enum DeliveryOutcome
{
    Delivered,
    TemporaryFailure,
    PermanentFailure,
    TechnicalFailure,
    NotAccepted,

    /// <summary>Sent but not yet reconciled, or reconciliation gave up after Notify's retention
    /// window passed.</summary>
    Unknown
}
