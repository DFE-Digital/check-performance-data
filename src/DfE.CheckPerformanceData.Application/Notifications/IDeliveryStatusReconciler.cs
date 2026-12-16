namespace DfE.CheckPerformanceData.Application.Notifications;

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
