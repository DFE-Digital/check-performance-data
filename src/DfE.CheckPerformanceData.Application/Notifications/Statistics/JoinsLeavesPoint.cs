namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record JoinsLeavesPoint(DateTime BucketStartUtc, int Joins, int Leaves);
