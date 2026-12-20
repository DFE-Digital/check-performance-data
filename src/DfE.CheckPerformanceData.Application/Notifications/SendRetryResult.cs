namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened when a retry of a send's failed emails was attempted.</summary>
public enum SendRetryResult
{
    Retried,
    NothingToRetry,
    Stopped,
    NotFound
}
