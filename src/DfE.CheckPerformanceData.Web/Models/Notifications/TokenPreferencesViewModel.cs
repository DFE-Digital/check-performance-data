using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>The preferences page reached by the link in an email, for a subscriber with no DfE
/// Sign-in account.</summary>
public sealed class TokenPreferencesViewModel
{
    public required string Token { get; init; }

    /// <summary>Null when the link is unknown, revoked or not a preferences link.</summary>
    public TokenPreferences? Preferences { get; init; }

    /// <summary>The London send time of each summary email, for the "How often" hint.</summary>
    public DigestSendTimeText SendTime { get; init; } = DigestSendTimeText.From(8, 1);
}
