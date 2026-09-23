using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class NotificationPreferencesViewModel
{
    public required SubscriptionPreferences Preferences { get; init; }

    /// <summary>
    /// Shown so the person can see which address these emails go to. It comes from the signed-in
    /// claims, so it is their own address and nobody else's.
    /// </summary>
    public required string Email { get; init; }
}
