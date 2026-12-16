namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The write side of subscriptions for a signed-in person. Every operation is idempotent: a
/// double-submitted form, a browser replaying a POST, or a second click on a control whose label
/// has not yet refreshed must all produce the same end state rather than an error page.
/// </summary>
public interface ISubscriptionService
{
    /// <summary>
    /// Follow a page. Creates the subscriber row on first use — signing in alone does not, because
    /// most people who sign in never subscribe to anything and a row per login would make this the
    /// service's largest personal-data store for no benefit. Returns true when this call created
    /// the follow, and false when the person already followed the page.
    /// </summary>
    Task<bool> FollowPageAsync(
        SubscriberIdentity identity, Guid pageNodeId, CancellationToken cancellationToken = default);

    Task UnfollowPageAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Join a list by its key. Returns <see cref="JoinListResult.NotJoined"/> when the list is unknown or closed, or the sign-in has no address. Returns
    /// <see cref="JoinListResult.NamesNeeded"/> when the list requires names and neither the sign-in
    /// claims nor <paramref name="typedNames"/> hold them. <paramref name="typedNames"/>
    /// is used in place of the sign-in claims when given — the caller has already asked the person
    /// directly, typically because the claims came back blank for a list that requires a name.
    /// <paramref name="sourcePageNodeId"/> is the page the person joined from. It is stored on a new
    /// membership only; a person already on the list keeps the page they first joined from. The
    /// caller must have checked that the page offers the list.
    /// </summary>
    Task<JoinListResult> JoinListAsync(
        SubscriberIdentity identity, string listKey, SubscriberNames? typedNames = null,
        CancellationToken cancellationToken = default, Guid? sourcePageNodeId = null);

    /// <summary>Leave a list. Leaving a closed list is still permitted — people may always get out.</summary>
    Task LeaveListAsync(string userSub, string listKey, CancellationToken cancellationToken = default);

    /// <summary>Everything this person follows. Scoped to the caller's own subject, never a supplied id.</summary>
    Task<SubscriptionPreferences> GetPreferencesAsync(
        string userSub, CancellationToken cancellationToken = default);

    /// <summary>Sets how often this person gets emails about pages, on every subscriber row of the
    /// person. False, with nothing changed, for an unknown value or a person with no subscriber row.</summary>
    Task<bool> SetCadenceAsync(string userSub, string cadence, CancellationToken cancellationToken = default);

    /// <summary>Remove every subscription this person has, keeping the subscriber row for audit.</summary>
    Task<int> UnsubscribeFromEverythingAsync(
        string userSub, CancellationToken cancellationToken = default);
}
