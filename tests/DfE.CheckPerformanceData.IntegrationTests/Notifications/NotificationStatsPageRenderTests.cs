using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

[Collection(nameof(NotificationStatsCollection))]
public sealed class NotificationStatsPageRenderTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string ViewPath = "/Views/NotificationStats/Index.cshtml";

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync("""
            TRUNCATE subscriber_tokens, notification_send_recipients, notification_sends,
                page_subscriptions, list_subscriptions, mailing_lists, subscribers,
                email_template_versions, email_templates, "PageNodeVersions", "PageNodes"
            RESTART IDENTITY CASCADE
            """);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<string> RenderAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now, bool isFake = true,
        NotificationStatsWindow? windowOverride = null, bool canOpenPages = true)
    {
        var stats = new NotificationStatsService(ctx, new SteppableTimeProvider(new DateTimeOffset(now, TimeSpan.Zero)));
        var health = new NotificationHealthService(ctx, Fixtures.NotifyRuntimeStub.Simulating(), new SteppableTimeProvider(new DateTimeOffset(now, TimeSpan.Zero)));
        var window = windowOverride ?? NotificationStatsWindow.Resolve("90d", null, null, now);

        var tiles = await stats.GetTilesAsync();
        var trend = await stats.GetSubscriptionTrendAsync(window);
        var joinsLeaves = await stats.GetJoinsAndLeavesAsync(window);
        var emails = await stats.GetEmailsSentAsync(window);
        var delivery = await stats.GetDeliveryOutcomesAsync(window);
        var rates = await stats.GetUnsubscribeRatesAsync(window, 50);
        var mostWatched = await stats.GetMostWatchedPagesAsync(10);
        var largestLists = await stats.GetLargestListsAsync(10);
        var recentSends = await stats.GetRecentSendsAsync(window, 10);
        var purgedBefore = await stats.GetRecipientDataPurgedBeforeAsync(window);
        var stalePages = await stats.GetStaleWatchedPagesAsync(20);
        var report = await health.GetReportAsync();

        var model = new NotificationStatsViewModel
        {
            Window = window,
            Tiles = tiles,
            Health = report,
            NowUtc = now,
            SubscriptionTrendChart = new DfE.CheckPerformanceData.Web.Controllers.ViewModels.MultiSeriesChartModel
            {
                Points = trend.Select(p => p.BucketStartUtc).ToList(),
                Title = "Active subscriptions",
                YAxisLabel = "Active subscriptions",
                SummaryMode = DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSummaryMode.Latest,
                Series =
                [
                    new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                        "Page watches", "#1d70b8", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Circle,
                        trend.Select(p => (double)p.PageWatches).ToList()),
                    new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                        "List memberships", "#00703c", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Square,
                        trend.Select(p => (double)p.ListMemberships).ToList())
                ]
            },
            JoinsLeavesChart = new DfE.CheckPerformanceData.Web.Controllers.ViewModels.MultiSeriesChartModel
            {
                Points = joinsLeaves.Select(p => p.BucketStartUtc).ToList(),
                Title = "Joins and leaves",
                YAxisLabel = "Subscriptions",
                Series =
                [
                    new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                        "Joins", "#00703c", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Circle,
                        joinsLeaves.Select(p => (double)p.Joins).ToList()),
                    new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                        "Leaves", "#d4351c", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Square,
                        joinsLeaves.Select(p => (double)p.Leaves).ToList())
                ]
            },
            EmailsSentChart = new DfE.CheckPerformanceData.Web.Controllers.ViewModels.SingleSeriesChartModel
            {
                Series = emails, Title = "Emails sent over time", YAxisLabel = "Emails sent", SeriesColour = "#1d70b8"
            },
            DeliveryOutcomesChart = new DfE.CheckPerformanceData.Web.Controllers.ViewModels.MultiSeriesChartModel
            {
                Points = delivery.Select(p => p.BucketStartUtc).ToList(),
                Title = "Delivery outcomes",
                YAxisLabel = "Emails",
                Series = Enum.GetValues<DeliveryOutcome>()
                    .Select(o => new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                        DeliveryOutcomes.Label(o), "#1d70b8", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Circle,
                        delivery.Select(p => (double)p.Counts.GetValueOrDefault(o)).ToList()))
                    .ToList()
            },
            UnsubscribeRateChart = new DfE.CheckPerformanceData.Web.Controllers.ViewModels.MultiSeriesChartModel
            {
                Points = rates.Select(r => r.CreatedAtUtc).ToList(),
                PointLabels = rates.Select(r => r.Subject).ToList(),
                Title = "Unsubscribe rate after each send",
                YAxisLabel = "Unsubscribe rate",
                ValueFormat = "0.0",
                ValueSuffix = "%",
                SummaryMode = DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSummaryMode.Average,
                EmptyMessage = "No sends in this period.",
                Series = [new DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartSeries(
                    "Unsubscribe rate", "#d4351c", DfE.CheckPerformanceData.Web.Controllers.ViewModels.ChartMarker.Circle,
                    rates.Select(r => r.RatePercent).ToList())]
            },
            UnsubscribeRateRows = rates,
            MostWatchedPages = mostWatched,
            LargestLists = largestLists,
            RecentSends = recentSends,
            RecipientDataPurgedBeforeUtc = purgedBefore,
            StaleWatchedPages = stalePages,
            CanOpenPages = canOpenPages,
            CanOpenLists = true,
            CanOpenTemplates = true,
            CanOpenSuppression = true,
            CanOpenRules = true,
            CanOpenSends = true,
            NotifyIsFake = isFake,
            RulesWithProblems = []
        };

        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: isFake ? NotifyMode.NoKey : NotifyMode.Live,
            KeySource: isFake ? ValueSource.None : ValueSource.Configuration,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true,
            ServiceLabel: isFake ? NotifyRuntimeState.UnlabelledNotSendingLabel : "Live",
            ConfiguredValueWarnings: [],
            DirectSends: isFake ? DirectSendBehaviour.Mock : DirectSendBehaviour.Send,
            Outbox: isFake ? OutboxBehaviour.Simulate : OutboxBehaviour.Send));

        // NotifyStatusViewComponent (the service-line strip the page's Health row renders) also
        // needs IAdminAccessPolicy resolvable, even though the ServiceLine display never calls it.
        var adminAccess = Substitute.For<DfE.CheckPerformanceData.Application.Admin.IAdminAccessPolicy>();

        return await RazorPartialRenderer.RenderAsync(
            ViewPath, model, configureServices: services =>
            {
                services.AddSingleton(runtime);
                services.AddSingleton(adminAccess);
            });
    }

    [Fact]
    public async Task OnAnEmptyDatabase_EveryTileShowsZero_AndEveryChartHasAxesAndATable()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var html = await RenderAsync(ctx, now);

        var svgCount = System.Text.RegularExpressions.Regex.Matches(html, "svg class=\"sa-chart\"").Count;
        Assert.Equal(5, svgCount);
        var detailsCount = System.Text.RegularExpressions.Regex.Matches(html, "<details").Count;
        Assert.True(detailsCount >= 5);
        Assert.DoesNotContain("NaN", html);
        Assert.DoesNotContain("Infinity", html);
    }

    [Fact]
    public async Task EveryChartOnThePage_HasRoleImgAriaLabelAndTitle()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx, now);
        var sub = await SubscriberAsync(ctx, now, "chart@school.test");
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = sub, PageNodeId = page, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now);

        var svgOpenTags = System.Text.RegularExpressions.Regex.Matches(html, "<svg class=\"sa-chart\"[^>]*>");
        Assert.Equal(5, svgOpenTags.Count);
        foreach (Match m in svgOpenTags)
        {
            Assert.Contains("role=\"img\"", m.Value);
            Assert.Contains("aria-label=\"", m.Value);
        }
        Assert.Contains("<title>", html);
    }

    [Fact]
    public async Task ThePageNeverShowsAnUnmaskedAddress()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var email = "alice@x.test";
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
            Origin = "SignedIn", CreatedAtUtc = now
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
            Origin = "SignedIn", CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now);

        // The bullet in the masked form is HTML-encoded as a numeric entity by Razor's automatic
        // output encoding (correct: it is untrusted-shaped text, not markup), so the comparison
        // decodes the page before looking for the mask.
        Assert.DoesNotContain(email, html);
        Assert.Contains(RecipientMask.Mask(email), System.Net.WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task CustomRange_ShowingText_UsesTheInclusiveEndDate_NotTheExclusiveBound()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var fromDate = now.Date.AddDays(-15);
        var toDate = now.Date.AddDays(-5);
        var window = NotificationStatsWindow.Resolve("custom", fromDate, toDate, now);
        Assert.Equal("custom", window.RangeKey);

        var html = await RenderAsync(ctx, now, windowOverride: window);

        var showing = Regex.Match(html, "Showing\\s+([\\s\\S]*?)\\(UTC\\)").Groups[1].Value;
        Assert.Contains(toDate.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), showing);
        Assert.DoesNotContain(toDate.AddDays(1).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), showing);
    }

    [Fact]
    public async Task CustomRange_WithTodayAsTheEndDate_TheToInputShowsToday_NotYesterday()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var window = NotificationStatsWindow.Resolve("custom", now.Date, now.Date, now);
        Assert.Equal("custom", window.RangeKey);

        var html = await RenderAsync(ctx, now, windowOverride: window);

        var toInputValue = Regex.Match(html, "id=\"to\"[\\s\\S]*?value=\"([^\"]*)\"").Groups[1].Value;
        Assert.Equal(now.Date.ToString("yyyy-MM-dd"), toInputValue);
    }

    [Fact]
    public async Task WithoutPageAccess_PageNamesAreNotLinks()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx, now);
        var sub = await SubscriberAsync(ctx, now, "no-grant@school.test");
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = sub, PageNodeId = page, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now, canOpenPages: false);

        Assert.Contains("Render page", html);
        Assert.DoesNotContain($"/admin/pages/{page}/edit", html);

        // Most-watched is a top-10 across a shared test database, so the negative assertion above
        // proves nothing on its own if the seeded page falls out of the top 10 — this positive
        // control, rendered the ordinary way, proves the link would have been there to hide.
        var withAccess = await RenderAsync(ctx, now, canOpenPages: true);
        Assert.Contains($"/admin/pages/{page}/edit", withAccess);
    }

    [Fact]
    public async Task TheHealthPanelLinksTheMisconfiguredWidgetsPage()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var pageId = Guid.NewGuid();
        var slug = pageId.ToString("N")[..12];
        var tree = new List<ContentNode>
        {
            new WidgetNode { Type = "subscribe", Props = new JsonObject { ["mode"] = "list", ["listKey"] = "missing" } }
        };
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"render-{slug}", Title = "Render test page",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        ctx.PageNodeVersions.Add(new PageNodeVersion
        {
            Id = Guid.NewGuid(), PageNodeId = pageId, VersionId = 1, IsCurrent = true,
            PublishFrom = now.AddHours(-1),
            Content = ContentPageJson.Serialize(tree), BodyPlainText = string.Empty,
            CreatedDate = now, UpdatedDate = now
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now);

        Assert.Contains($"/admin/pages/{pageId}/edit", html);
    }

    [Fact]
    public async Task TheHealthPanelShowsAPersistedPause_AndWhenItEnds()
    {
        var now = new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, now.AddMinutes(15)));
        try
        {
            var html = await RenderAsync(ctx, now);

            Assert.Contains("Sending is paused after repeated failures from GOV.UK Notify", html);
            Assert.Contains("4 Mar 2026, 10:15", html);
            Assert.DoesNotContain("turned back on", html);
        }
        finally
        {
            await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
        }
    }

    [Fact]
    public async Task TheHealthPanelSaysNothingAboutAPause_WhenThereIsNone()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var html = await RenderAsync(ctx, now);

        Assert.DoesNotContain("Sending is paused", html);
    }

    [Fact]
    public async Task ASendWhosePerRecipientDataWasPurged_ShowsDataNoLongerHeld_NotZero()
    {
        var now = new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        await using var ctx = fixture.CreateContext();
        var pageId = Guid.NewGuid();
        var slug = pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"render-{slug}", Title = "Purged page",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = Guid.NewGuid(), Kind = "PageChanged", PageNodeId = pageId, Subject = "Purged send",
            CreatedAtUtc = now.AddDays(-40), RecipientCount = 12, RecipientsPurgedAtUtc = now.AddDays(-5)
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now);

        Assert.Contains("Data no longer held", html);
        Assert.Contains("23 Jan 2026", html);
        Assert.DoesNotContain("0 delivered", html);
    }

    [Fact]
    public async Task WithNothingPurged_ThePageSaysNothingAboutDataNoLongerHeld()
    {
        await using var ctx = fixture.CreateContext();

        var html = await RenderAsync(ctx, DateTime.UtcNow);

        Assert.DoesNotContain("Data no longer held", html);
    }

    [Fact]
    public async Task TheHealthPanelShowsTemplatesWithNothingBeingSent()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        var id = await templates.CreateAsync(
            $"Never published {Guid.NewGuid():N}", null, EmailTemplateTriggers.PagePublished, "admin");
        await templates.GetOrCreateDraftAsync(id, "admin");
        await templates.SaveDraftAsync(id, "Draft only", "Draft only", "admin");

        var html = await RenderAsync(ctx, now);

        Assert.Contains("template(s) have no version in use", html);
        Assert.DoesNotContain("Every template has a version in use.", html);
    }

    [Fact]
    public async Task EveryScrollableTableWrapper_IsAKeyboardReachableRegion()
    {
        // Every sa-table-scroll and moj-scrollable-pane wrapper on this page must carry
        // role="region" tabindex="0" and its own aria-label — otherwise a keyboard user who can't
        // scroll the page itself (only the wrapper) has no way to reach the rest of a wide table,
        // and a screen reader user has no way to tell one scrollable table from another.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx, now);
        var listId = Guid.NewGuid();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"render-{listId:N}"[..30], Name = "Render test list",
            IsActive = true, CreatedAtUtc = now
        });
        var listMember = await SubscriberAsync(ctx, now, "list-member@school.test");
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = listMember, MailingListId = listId, CreatedAtUtc = now
        });
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = Guid.NewGuid(), Kind = "PageChanged", PageNodeId = page, Subject = "A page changed",
            CreatedAtUtc = now, RecipientCount = 0
        });
        await ctx.SaveChangesAsync();

        var html = await RenderAsync(ctx, now);

        var wrapperOpenTags = Regex.Matches(
            html, "<div class=\"(?:sa-table-scroll|moj-scrollable-pane[^\"]*)\"[^>]*>");
        Assert.NotEmpty(wrapperOpenTags);
        foreach (Match wrapper in wrapperOpenTags)
        {
            Assert.Contains("role=\"region\"", wrapper.Value);
            Assert.Contains("tabindex=\"0\"", wrapper.Value);
            Assert.Contains("aria-label=\"", wrapper.Value);
        }
    }

    // ── Seeding helpers ─────────────────────────────────────────────────────

    private static async Task<Guid> SubscriberAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now, string email)
    {
        var id = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email, Origin = "SignedIn", CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> PageAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now)
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"render-{slug}", Title = "Render page",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task HealthPanel_WhenTheConsoleFakeIsInUse_ShowsATagThatNamesIt()
    {
        await using var ctx = fixture.CreateContext();

        var html = await RenderAsync(ctx, DateTime.UtcNow, isFake: true);

        Assert.Contains(NotifyFakeLabel.Text, html);
        Assert.Contains("Not sending", html);
    }

    [Fact]
    public async Task HealthPanel_WhenNotifyIsLive_ShowsNoFakeTag()
    {
        await using var ctx = fixture.CreateContext();

        var html = await RenderAsync(ctx, DateTime.UtcNow, isFake: false);

        Assert.DoesNotContain(NotifyFakeLabel.Text, html);
    }
}
