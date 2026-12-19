namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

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

    /// <summary>
    /// The creation time of the latest send in the window whose per-recipient rows the recipient
    /// purge has deleted, or null when none in the window was purged. Emails sent, delivery
    /// outcomes and unsubscribe rates for sends up to this time are no longer held, so the page
    /// says so rather than showing them as zero.
    /// </summary>
    Task<DateTime?> GetRecipientDataPurgedBeforeAsync(NotificationStatsWindow window, CancellationToken ct = default);
}
