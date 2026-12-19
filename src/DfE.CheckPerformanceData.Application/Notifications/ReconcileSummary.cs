namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What one reconciliation pass did, for the worker's own log line.</summary>
public sealed record ReconcileSummary(
    int SendsExamined, int ApiCalls, int StatusesRecorded, int Suppressed, int Requeued, int ExpiredUnknown,
    int EmailLogChecked = 0, int EmailLogRecorded = 0);
