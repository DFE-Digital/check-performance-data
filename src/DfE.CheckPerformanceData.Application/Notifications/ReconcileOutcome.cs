namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What reconciliation did, for logging and for the one case a person should be told about.
/// </summary>
public enum ReconcileOutcome
{
    /// <summary>No subscriber row for this person, and none created. The common case by far.</summary>
    NothingToDo,

    /// <summary>An existing row for this subject was refreshed.</summary>
    Refreshed,

    /// <summary>An anonymous row for this address was claimed by this subject.</summary>
    Claimed,

    /// <summary>An anonymous row was folded into this subject's existing row.</summary>
    Merged,

    /// <summary>
    /// Two rows with different subjects share this address. Deliberately left alone — two accounts
    /// are two accounts — and surfaced so somebody can look.
    /// </summary>
    AmbiguousLeftAlone
}
