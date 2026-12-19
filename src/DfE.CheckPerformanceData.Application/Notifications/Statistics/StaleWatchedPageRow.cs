namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record StaleWatchedPageRow(
    Guid PageNodeId, string Title, string Path, bool IsDeleted, int Watchers, DateTime? LastPublishedUtc);
