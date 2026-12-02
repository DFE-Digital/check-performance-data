namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What one reconciliation pass did, for the worker's own log line.</summary>
public sealed record ReconcileSummary(
    int SendsExamined, int ApiCalls, int StatusesRecorded, int Suppressed, int Requeued, int ExpiredUnknown,
    int EmailLogChecked = 0, int EmailLogRecorded = 0);

/// <summary>
/// Polls GOV.UK Notify for the delivery outcome of every send still worth asking about, records
/// what it learns, and suppresses addresses that prove undeliverable.
/// </summary>
public interface IDeliveryStatusReconciler
{
    /// <summary>
    /// Claims a batch of due sends — disjoint across worker replicas — and reconciles each one.
    /// </summary>
    Task<ReconcileSummary> ReconcileDueAsync(DateTime nowUtc, CancellationToken cancellationToken = default);
}
