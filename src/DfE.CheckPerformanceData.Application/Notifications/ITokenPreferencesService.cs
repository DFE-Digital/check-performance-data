namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A page on the preferences page. <see cref="Path"/> has no leading slash.</summary>
public sealed record TokenPreferencesPage(Guid Id, string Title, string Path);

/// <summary>A mailing list on the preferences page.</summary>
public sealed record TokenPreferencesList(Guid Id, string Name);

/// <summary>What the holder of a preferences link gets emails about, each in title order.</summary>
public sealed record TokenPreferences(
    IReadOnlyList<TokenPreferencesPage> Pages, IReadOnlyList<TokenPreferencesList> Lists,
    string Cadence = DigestCadences.Immediate);

/// <summary>
/// The preferences page for a subscriber with no DfE Sign-in account, reached only by the
/// <see cref="SubscriberTokenScope.ManagePreferences"/> link in their emails. The token is the only
/// thing that names the subscriber, so no request value can reach somebody else's subscriptions.
/// Every method treats an unknown, revoked or other-purpose token the same way.
/// </summary>
public interface ITokenPreferencesService
{
    /// <summary>Null when the token does not open a preferences page.</summary>
    Task<TokenPreferences?> GetAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Stops the token holder's emails about one page. False when the token does not open
    /// a preferences page.</summary>
    Task<bool> StopPageAsync(string token, Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>Takes the token holder off one mailing list. False when the token does not open a
    /// preferences page.</summary>
    Task<bool> LeaveListAsync(string token, Guid mailingListId, CancellationToken cancellationToken = default);

    /// <summary>Sets how often the token holder gets emails about pages. False when the token does
    /// not open a preferences page or the value is not one of <see cref="DigestCadences"/>.</summary>
    Task<bool> SetCadenceAsync(string token, string cadence, CancellationToken cancellationToken = default);
}
