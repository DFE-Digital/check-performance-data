namespace DfE.CheckPerformanceData.Application.Notifications;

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
