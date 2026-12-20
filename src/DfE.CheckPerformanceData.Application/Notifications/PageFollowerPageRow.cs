namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page that has followers, as listed on the admin Pages screen.</summary>
public sealed record PageFollowerPageRow(
    Guid PageId, string Title, string? Path, int FollowerCount, bool PageDeleted);
