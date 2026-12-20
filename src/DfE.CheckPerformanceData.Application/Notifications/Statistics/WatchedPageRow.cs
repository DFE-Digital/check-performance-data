namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record WatchedPageRow(Guid PageNodeId, string Title, string Path, bool IsDeleted, int Watchers);
