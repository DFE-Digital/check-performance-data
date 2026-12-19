using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationStatsControllerTests
{
    private readonly INotificationStatsService _stats = Substitute.For<INotificationStatsService>();
    private readonly INotificationHealthService _health = Substitute.For<INotificationHealthService>();
    private readonly INotificationRuleService _rules = Substitute.For<INotificationRuleService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();

    private NotificationStatsController Sut(bool notifyIsFake = true, DateTime? now = null)
    {
        StubEmpties();
        var at = now ?? DateTime.UtcNow;
        _stats.ResolveWindow(Arg.Any<string?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>())
            .Returns(c => new ResolvedStatsWindow(
                NotificationStatsWindow.Resolve(c.ArgAt<string?>(0), c.ArgAt<DateTime?>(1), c.ArgAt<DateTime?>(2), at), at));
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: notifyIsFake ? NotifyMode.NoKey : NotifyMode.Live,
            KeySource: notifyIsFake ? ValueSource.None : ValueSource.Configuration,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true,
            ServiceLabel: notifyIsFake ? NotifyRuntimeState.UnlabelledNotSendingLabel : "Live",
            ConfiguredValueWarnings: [],
            DirectSends: notifyIsFake ? DirectSendBehaviour.Mock : DirectSendBehaviour.Send,
            Outbox: notifyIsFake ? OutboxBehaviour.Simulate : OutboxBehaviour.Send));
        var controller = new NotificationStatsController(_stats, _health, _rules, _access, runtime);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
        };
        return controller;
    }

    private void StubEmpties()
    {
        _stats.GetTilesAsync(Arg.Any<CancellationToken>()).Returns(new NotificationStatsTiles(
            0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0), 0, 0));
        _stats.GetSubscriptionTrendAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<SubscriptionTrendPoint>)[]);
        _stats.GetJoinsAndLeavesAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<JoinsLeavesPoint>)[]);
        _stats.GetEmailsSentAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<Application.Analytics.VolumeBucket>)[]);
        _stats.GetDeliveryOutcomesAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<DeliveryOutcomePoint>)[]);
        _stats.GetUnsubscribeRatesAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<SendUnsubscribeRate>)[]);
        _stats.GetMostWatchedPagesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<WatchedPageRow>)[]);
        _stats.GetLargestListsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<ListSizeRow>)[]);
        _stats.GetRecentSendsAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<RecentSendRow>)[]);
        _stats.GetStaleWatchedPagesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<StaleWatchedPageRow>)[]);
        _health.GetReportAsync(Arg.Any<CancellationToken>()).Returns(
            new NotificationHealthReport([], [], [], 0, 0, [], 0, null, [], false));
        _rules.GetAllAsync(Arg.Any<CancellationToken>()).Returns((IReadOnlyList<NotificationRuleView>)[]);
    }

    [Fact]
    public void TheControllerIsGatedOnTheStatisticsKey()
    {
        var gate = typeof(NotificationStatsController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationStats, gate!.SectionKey);

        var route = typeof(NotificationStatsController)
            .GetMethod(nameof(NotificationStatsController.Index))!
            .GetCustomAttribute<HttpGetAttribute>();
        Assert.Equal("admin/notifications/stats", route!.Template);
    }

    [Fact]
    public async Task Index_ResolvesTheWindowFromTheQuery()
    {
        var now = DateTime.UtcNow;
        var from = now.Date.AddDays(-10);
        var to = now.Date.AddDays(-3);

        var result = await Sut(now: now).Index(
            "custom", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationStatsViewModel>(view.Model);
        Assert.Equal("custom", model.Window.RangeKey);
        Assert.Equal(from, model.Window.FromUtc);
        Assert.Equal(now.Date.AddDays(-2), model.Window.ToUtc);
    }

    [Fact]
    public async Task Index_PassesThePurgeMarkerToTheView()
    {
        var now = DateTime.UtcNow;
        var purgedBefore = now.AddDays(-40);
        _stats.GetRecipientDataPurgedBeforeAsync(Arg.Any<NotificationStatsWindow>(), Arg.Any<CancellationToken>())
            .Returns(purgedBefore);

        var result = await Sut(now: now).Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(purgedBefore, model.RecipientDataPurgedBeforeUtc);
    }

    [Fact]
    public void TheController_TakesNoTimeProvider()
    {
        // The stats service owns the clock, so the controller stays thin.
        Assert.All(typeof(NotificationStatsController).GetConstructors(), c =>
            Assert.DoesNotContain(c.GetParameters(), p => typeof(TimeProvider).IsAssignableFrom(p.ParameterType)));
    }

    [Fact]
    public async Task Index_UsesTheServicesWindowAndNow()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

        var result = await Sut(now: now).Index("30d", null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(now, model.NowUtc);
        Assert.Equal("30d", model.Window.RangeKey);
        _stats.Received(1).ResolveWindow("30d", null, null);
    }

    [Fact]
    public async Task Index_MalformedDates_FallBackToTheDefault()
    {
        var now = DateTime.UtcNow;

        var result = await Sut(now: now).Index("custom", "not-a-date", "also-not-a-date", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationStatsViewModel>(view.Model);
        Assert.Equal("90d", model.Window.RangeKey);
        _stats.Received(1).ResolveWindow("custom", null, null);
    }

    [Fact]
    public async Task Index_LinksFollowTheViewersGrants()
    {
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.ContentPages).Returns(true);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingLists).Returns(false);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplates).Returns(false);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationRules).Returns(false);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationSends).Returns(false);

        var result = await Sut().Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(((ViewResult)result).Model);
        Assert.True(model.CanOpenPages);
        Assert.False(model.CanOpenLists);
        Assert.False(model.CanOpenSuppression);
        Assert.False(model.CanOpenTemplates);
        Assert.False(model.CanOpenRules);
        Assert.False(model.CanOpenSends);
    }

    [Fact]
    public async Task Index_CanOpenSends_ReflectsTheGrant()
    {
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationSends).Returns(true);

        var result = await Sut().Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(((ViewResult)result).Model);
        Assert.True(model.CanOpenSends);
    }

    [Fact]
    public async Task Index_LinksFollowTheViewersGrants_MailingLists()
    {
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingLists).Returns(true);

        var result = await Sut().Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(((ViewResult)result).Model);
        Assert.True(model.CanOpenLists);
        Assert.True(model.CanOpenSuppression);
    }

    [Fact]
    public async Task Index_ReportsFakeNotify()
    {
        var result = await Sut(notifyIsFake: true).Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(((ViewResult)result).Model);
        Assert.True(model.NotifyIsFake);
    }

    [Fact]
    public async Task Index_ReportsRealNotify()
    {
        var result = await Sut(notifyIsFake: false).Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<NotificationStatsViewModel>(((ViewResult)result).Model);
        Assert.False(model.NotifyIsFake);
    }
}
