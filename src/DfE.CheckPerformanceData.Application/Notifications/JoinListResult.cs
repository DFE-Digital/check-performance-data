namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The outcome of a request to join a list.</summary>
public enum JoinListResult
{
    /// <summary>The person is on the list.</summary>
    Done = 0,

    /// <summary>The list requires names and none are available. Nothing was stored.</summary>
    NamesNeeded,

    /// <summary>
    /// The list is closed or unknown, or the sign-in has no email address. Nothing was stored,
    /// so the caller must not tell the person that they joined.
    /// </summary>
    NotJoined
}
