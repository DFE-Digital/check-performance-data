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

/// <summary>
/// Keeps one person from becoming two subscribers.
///
/// Once an address can arrive either from DfE Sign-in or from an open signup form, the same person
/// will appear in both identity spaces — join a list from a phone on Saturday, sign in at work on
/// Monday. This runs at sign-in and folds those together.
///
/// It deliberately creates nothing. Most people who sign in never subscribe to anything, and a
/// subscriber row per login would make this the service's largest store of personal data in
/// exchange for nothing.
/// </summary>
public interface ISubscriberReconciler
{
    Task<ReconcileOutcome> ReconcileAsync(
        SubscriberIdentity identity, CancellationToken cancellationToken = default);
}
