namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One suppressed address, for the admin screen.</summary>
public sealed record SuppressedSubscriber(
    Guid SubscriberId, string Email, string Reason, DateTime SuppressedAtUtc,
    bool SignedIn, DateTime? PreviouslyClearedAtUtc);
