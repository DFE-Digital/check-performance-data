namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record FollowedPage(Guid PageNodeId, string Title, string Path, DateTime SinceUtc);
