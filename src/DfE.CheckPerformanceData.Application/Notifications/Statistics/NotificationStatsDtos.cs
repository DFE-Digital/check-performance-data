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

public sealed record SubscriptionTrendPoint(DateTime BucketStartUtc, int PageWatches, int ListMemberships);

public sealed record JoinsLeavesPoint(DateTime BucketStartUtc, int Joins, int Leaves);

public sealed record DeliveryOutcomePoint(
    DateTime BucketStartUtc, IReadOnlyDictionary<DeliveryOutcome, int> Counts);

public sealed record SendUnsubscribeRate(
    Guid SendId, DateTime CreatedAtUtc, string Subject, int Recipients, int Unsubscribed, bool WindowOpen)
{
    public double RatePercent => Recipients == 0 ? 0d : 100d * Unsubscribed / Recipients;
}

public sealed record WatchedPageRow(Guid PageNodeId, string Title, string Path, bool IsDeleted, int Watchers);

public sealed record ListSizeRow(Guid Id, string Key, string Name, bool IsActive, int Members, int JoinedLast30Days);

public sealed record RecentSendRow(
    Guid SendId,
    DateTime CreatedAtUtc,
    string Subject,
    Guid? PageNodeId,
    string? PageTitle,
    string? TriggeredBy,
    int Recipients,
    DeliveryBreakdown Delivery,
    int Pending,
    int InFlight,
    int Skipped,
    bool Cancelled,
    bool Completed,
    string Kind = NotificationSendKinds.PageChanged,
    int Held = 0,
    int HeldWaiting = 0);

public sealed record StaleWatchedPageRow(
    Guid PageNodeId, string Title, string Path, bool IsDeleted, int Watchers, DateTime? LastPublishedUtc);

/// <summary>The reporting window for one dashboard request, and the instant it was worked out at.</summary>
public sealed record ResolvedStatsWindow(NotificationStatsWindow Window, DateTime NowUtc);

/// <summary>Reads notification statistics. One method per query, so a perf test can time each read
/// independently.</summary>
public interface INotificationStatsService
{
    /// <summary>Works out the reporting window from the query values and the service's clock.
    /// Unusable values give the default window.</summary>
    ResolvedStatsWindow ResolveWindow(string? range, DateTime? from, DateTime? to);

    Task<NotificationStatsTiles> GetTilesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<SubscriptionTrendPoint>> GetSubscriptionTrendAsync(
        NotificationStatsWindow window, CancellationToken ct = default);

    Task<IReadOnlyList<JoinsLeavesPoint>> GetJoinsAndLeavesAsync(
        NotificationStatsWindow window, CancellationToken ct = default);

    Task<IReadOnlyList<Analytics.VolumeBucket>> GetEmailsSentAsync(
        NotificationStatsWindow window, CancellationToken ct = default);

    Task<IReadOnlyList<DeliveryOutcomePoint>> GetDeliveryOutcomesAsync(
        NotificationStatsWindow window, CancellationToken ct = default);

    Task<IReadOnlyList<SendUnsubscribeRate>> GetUnsubscribeRatesAsync(
        NotificationStatsWindow window, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<WatchedPageRow>> GetMostWatchedPagesAsync(int limit, CancellationToken ct = default);

    Task<IReadOnlyList<ListSizeRow>> GetLargestListsAsync(int limit, CancellationToken ct = default);

    Task<IReadOnlyList<RecentSendRow>> GetRecentSendsAsync(
        NotificationStatsWindow window, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<StaleWatchedPageRow>> GetStaleWatchedPagesAsync(int limit, CancellationToken ct = default);
}
