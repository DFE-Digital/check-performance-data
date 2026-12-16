using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class NotificationStatsViewModel
{
    public required NotificationStatsWindow Window { get; init; }
    public required NotificationStatsTiles Tiles { get; init; }
    public required NotificationHealthReport Health { get; init; }

    /// <summary>The clock instant the page was built from — every "how long ago" on this page reads
    /// this rather than the wall clock, so the whole page is reproducible from one captured time.</summary>
    public required DateTime NowUtc { get; init; }

    public required MultiSeriesChartModel SubscriptionTrendChart { get; init; }
    public required MultiSeriesChartModel JoinsLeavesChart { get; init; }
    public required SingleSeriesChartModel EmailsSentChart { get; init; }
    public required MultiSeriesChartModel DeliveryOutcomesChart { get; init; }
    public required MultiSeriesChartModel UnsubscribeRateChart { get; init; }
    public required IReadOnlyList<SendUnsubscribeRate> UnsubscribeRateRows { get; init; }

    public required IReadOnlyList<WatchedPageRow> MostWatchedPages { get; init; }
    public required IReadOnlyList<ListSizeRow> LargestLists { get; init; }
    public required IReadOnlyList<RecentSendRow> RecentSends { get; init; }

    /// <summary>See <see cref="INotificationStatsService.GetRecipientDataPurgedBeforeAsync"/>.
    /// Null when nothing in the window was purged.</summary>
    public DateTime? RecipientDataPurgedBeforeUtc { get; init; }
    public required IReadOnlyList<StaleWatchedPageRow> StaleWatchedPages { get; init; }

    public required bool CanOpenPages { get; init; }
    public required bool CanOpenLists { get; init; }
    public required bool CanOpenTemplates { get; init; }
    public required bool CanOpenSuppression { get; init; }
    public required bool CanOpenRules { get; init; }
    public required bool CanOpenSends { get; init; }

    public required bool NotifyIsFake { get; init; }

    public required IReadOnlyList<Application.Notifications.NotificationRuleView> RulesWithProblems { get; init; }
}
