namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The page a follower list belongs to. <see cref="Path"/> is null only for a page whose row has gone.</summary>
public sealed record PageFollowerPageInfo(
    Guid PageId, string Title, string? Path, bool PageDeleted, int FollowerCount);
