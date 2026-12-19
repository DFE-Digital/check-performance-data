namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>The eight "last 30 days" (or point-in-time) tiles at the top of the dashboard.</summary>
public sealed record NotificationStatsTiles(
    int Subscribers,
    int PageWatches,
    int ListMemberships,
    int SendsLast30Days,
    int CancelledSendsLast30Days,
    int EmailsSentLast30Days,
    DeliveryBreakdown DeliveryLast30Days,
    int Suppressed,
    int UnsubscribesLast30Days);
