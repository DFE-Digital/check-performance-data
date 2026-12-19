namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The outcome of a retry. <paramref name="Retried"/> is the number of rows put back in
/// the queue.</summary>
public sealed record SendRetryOutcome(SendRetryResult Result, int Retried);
