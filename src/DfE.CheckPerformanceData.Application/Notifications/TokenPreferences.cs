namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the holder of a preferences link gets emails about, each in title order.</summary>
public sealed record TokenPreferences(
    IReadOnlyList<TokenPreferencesPage> Pages, IReadOnlyList<TokenPreferencesList> Lists,
    string Cadence = DigestCadence.Immediate);
