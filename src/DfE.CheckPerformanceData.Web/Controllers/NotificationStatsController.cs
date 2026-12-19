using System.Globalization;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The notification statistics dashboard: how many people follow pages and mailing lists, and what
// happened to the emails sent to them — plus a health panel of failure modes that are otherwise
// silent (a misconfigured sign-up widget, an unpublished template draft, a stuck send).
[RequireAdminSection(AdminNavKeys.NotificationStats)]
public sealed class NotificationStatsController(
    INotificationStatsService statsService,
    INotificationHealthService healthService,
    INotificationRuleService ruleService,
    IAdminAccessPolicy accessPolicy,
    INotifyRuntime notifyRuntime) : Controller
{
    private const int TableRowLimit = 10;
    private const int UnsubscribeRateLimit = 50;
    private const int StaleTableLimit = 20;

    [HttpGet("admin/notifications/stats")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? range, string? from, string? to, CancellationToken ct)
    {
        Response.NoStore();
        var (window, now) = statsService.ResolveWindow(range, ParseDate(from), ParseDate(to));

        var tiles = await statsService.GetTilesAsync(ct);
        var trend = await statsService.GetSubscriptionTrendAsync(window, ct);
        var joinsLeaves = await statsService.GetJoinsAndLeavesAsync(window, ct);
        var emailsSent = await statsService.GetEmailsSentAsync(window, ct);
        var deliveryOutcomes = await statsService.GetDeliveryOutcomesAsync(window, ct);
        var unsubscribeRates = await statsService.GetUnsubscribeRatesAsync(window, UnsubscribeRateLimit, ct);
        var mostWatchedPages = await statsService.GetMostWatchedPagesAsync(TableRowLimit, ct);
        var largestLists = await statsService.GetLargestListsAsync(TableRowLimit, ct);
        var recentSends = await statsService.GetRecentSendsAsync(window, TableRowLimit, ct);
        var recipientDataPurgedBefore = await statsService.GetRecipientDataPurgedBeforeAsync(window, ct);
        var staleWatchedPages = await statsService.GetStaleWatchedPagesAsync(StaleTableLimit, ct);

        var health = await healthService.GetReportAsync(ct);
        var rules = await ruleService.GetAllAsync(ct);
        var notifyState = await notifyRuntime.GetStateAsync(ct);

        var model = new NotificationStatsViewModel
        {
            Window = window,
            Tiles = tiles,
            Health = health,
            NowUtc = now,
            SubscriptionTrendChart = BuildTrendChart(trend),
            JoinsLeavesChart = BuildJoinsLeavesChart(joinsLeaves),
            EmailsSentChart = new SingleSeriesChartModel
            {
                Series = emailsSent,
                Title = "Emails sent over time",
                YAxisLabel = "Emails sent",
                SeriesColour = "#1d70b8"
            },
            DeliveryOutcomesChart = BuildDeliveryChart(deliveryOutcomes),
            UnsubscribeRateChart = BuildUnsubscribeRateChart(unsubscribeRates),
            UnsubscribeRateRows = unsubscribeRates,
            MostWatchedPages = mostWatchedPages,
            LargestLists = largestLists,
            RecentSends = recentSends,
            RecipientDataPurgedBeforeUtc = recipientDataPurgedBefore,
            StaleWatchedPages = staleWatchedPages,
            CanOpenPages = await accessPolicy.CanAccessAsync(User, AdminNavKeys.ContentPages),
            CanOpenLists = await accessPolicy.CanAccessAsync(User, AdminNavKeys.MailingLists),
            CanOpenTemplates = await accessPolicy.CanAccessAsync(User, AdminNavKeys.NotificationTemplates),
            CanOpenSuppression = await accessPolicy.CanAccessAsync(User, AdminNavKeys.MailingLists),
            CanOpenRules = await accessPolicy.CanAccessAsync(User, AdminNavKeys.NotificationRules),
            CanOpenSends = await accessPolicy.CanAccessAsync(User, AdminNavKeys.NotificationSends),
            NotifyIsFake = !notifyState.IsLive,
            RulesWithProblems = rules.Where(r => r.Problem != NotificationRuleProblem.None).ToList()
        };

        return View(model);
    }

    // Parsed as a plain "yyyy-MM-dd" string rather than a DateTime? action parameter, sidestepping
    // the model-binding quirk the search dashboard works around at the request level: a malformed
    // or missing value here simply resolves to null, and the window falls back to the default.
    private static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        return DateTime.TryParseExact(
            value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static MultiSeriesChartModel BuildTrendChart(IReadOnlyList<SubscriptionTrendPoint> points) => new()
    {
        Points = points.Select(p => p.BucketStartUtc).ToList(),
        Title = "Active subscriptions",
        YAxisLabel = "Active subscriptions",
        SummaryMode = ChartSummaryMode.Latest,
        Series =
        [
            new ChartSeries("Page watches", "#1d70b8", ChartMarker.Circle, points.Select(p => (double)p.PageWatches).ToList()),
            new ChartSeries("List memberships", "#00703c", ChartMarker.Square, points.Select(p => (double)p.ListMemberships).ToList())
        ]
    };

    private static MultiSeriesChartModel BuildJoinsLeavesChart(IReadOnlyList<JoinsLeavesPoint> points) => new()
    {
        Points = points.Select(p => p.BucketStartUtc).ToList(),
        Title = "Joins and leaves",
        YAxisLabel = "Subscriptions",
        Series =
        [
            new ChartSeries("Joins", "#00703c", ChartMarker.Circle, points.Select(p => (double)p.Joins).ToList()),
            new ChartSeries("Leaves", "#d4351c", ChartMarker.Square, points.Select(p => (double)p.Leaves).ToList())
        ]
    };

    private static MultiSeriesChartModel BuildDeliveryChart(IReadOnlyList<DeliveryOutcomePoint> points) => new()
    {
        Points = points.Select(p => p.BucketStartUtc).ToList(),
        Title = "Delivery outcomes",
        YAxisLabel = "Emails",
        SummaryMode = ChartSummaryMode.Total,
        Series = DeliveryColours.ReadingOrder
            .Select(outcome => new ChartSeries(
                DeliveryOutcomes.Label(outcome),
                DeliveryColours.For(outcome),
                DeliveryColours.MarkerFor(outcome),
                points.Select(p => (double)p.Counts.GetValueOrDefault(outcome)).ToList()))
            .ToList()
    };

    private static MultiSeriesChartModel BuildUnsubscribeRateChart(IReadOnlyList<SendUnsubscribeRate> rows) => new()
    {
        Points = rows.Select(r => r.CreatedAtUtc).ToList(),
        PointLabels = rows.Select(r => r.Subject).ToList(),
        Title = "Unsubscribe rate after each send",
        YAxisLabel = "Unsubscribe rate",
        XAxisLabel = "Sends, oldest to newest",
        FirstColumnHeader = "Sent (UTC)",
        ValueFormat = "0.0",
        ValueSuffix = "%",
        SummaryMode = ChartSummaryMode.Average,
        EmptyMessage = "No sends in this period.",
        Series = [new ChartSeries("Unsubscribe rate", "#d4351c", ChartMarker.Circle, rows.Select(r => r.RatePercent).ToList())]
    };
}
