namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened when a stop was attempted.</summary>
public enum SendStopResult
{
    Stopped,
    AlreadyStopped,
    AlreadyFinished,
    NotFound
}
