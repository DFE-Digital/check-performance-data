namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record SubscriptionTrendPoint(DateTime BucketStartUtc, int PageWatches, int ListMemberships);
