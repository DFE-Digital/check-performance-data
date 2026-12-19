namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One follower of one page. The address is shown to admins who hold the subscriber-data
/// section. <see cref="SignedIn"/> is false for a follower who confirmed their address by email and
/// has no DfE Sign-in account; their <see cref="DisplayName"/> is the name they gave, if any.</summary>
public sealed record PageFollowerRow(
    Guid SubscriberId, string Email, string? DisplayName, DateTime FollowedSinceUtc, bool SignedIn = true);
