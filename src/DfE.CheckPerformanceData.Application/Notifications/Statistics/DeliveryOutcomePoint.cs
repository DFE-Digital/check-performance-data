namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record DeliveryOutcomePoint(
    DateTime BucketStartUtc, IReadOnlyDictionary<DeliveryOutcome, int> Counts);
