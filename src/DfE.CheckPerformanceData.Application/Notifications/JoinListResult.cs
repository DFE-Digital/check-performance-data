namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The outcome of a request to join a list.</summary>
public enum JoinListResult
{
    /// <summary>The person is on the list, or the list is closed or unknown and nothing was stored.</summary>
    Done = 0,

    /// <summary>The list requires names and none are available. Nothing was stored.</summary>
    NamesNeeded
}
