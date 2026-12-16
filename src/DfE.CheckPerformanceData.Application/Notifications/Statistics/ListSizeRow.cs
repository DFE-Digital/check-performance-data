namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record ListSizeRow(Guid Id, string Key, string Name, bool IsActive, int Members, int JoinedLast30Days);
