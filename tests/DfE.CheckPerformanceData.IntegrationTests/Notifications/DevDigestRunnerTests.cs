using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The development runner gathers one cadence now, whatever the schedule did before. It forgets
/// that cadence's recorded runs, then runs the real gather. The other cadence keeps its runs.
/// Every test uses its own dates in 2032; the clock is a fake.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DevDigestRunnerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _createdTemplateIds = [];

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // 08:05 UTC is after the 08:00 London due time in March.
    private static DateTimeOffset At(int day) => new(2032, 3, day, 8, 5, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var seed = new EmailTemplateService(ctx, null, new FakeClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var before = await ctx.EmailTemplates.Select(t => t.Id).ToListAsync();
        await seed.EnsureSystemTemplatesAsync();
        _createdTemplateIds.AddRange((await ctx.EmailTemplates.Select(t => t.Id).ToListAsync()).Except(before));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var runs = await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2032).ToListAsync();
        var digestSendIds = runs.Where(r => r.NotificationSendId != null).Select(r => r.NotificationSendId!.Value).ToList();
        var pageSendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        var sendIds = digestSendIds.Concat(pageSendIds).ToList();
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2032).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateEvents.Where(e => _createdTemplateIds.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _createdTemplateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _createdTemplateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> HeldChangeAsync(string cadence)
    {
        var pageId = Guid.NewGuid();
        var subscriberId = Guid.NewGuid();
        var slug = pageId.ToString("N")[..12];
        _pageIds.Add(pageId);
        _subscriberIds.Add(subscriberId);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageNodes.Add(new PageNode
            {
                Id = pageId, Segment = slug, Path = $"dev-digest-{slug}", Title = "Dev digest page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                DigestCadence = cadence
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var outboxCtx = fixture.CreateContext();
        return (await new NotificationOutbox(outboxCtx).EnqueuePageChangeAsync(
            pageId, "Page updated", null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
    }

    private static ISettingService Settings()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(8);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(1);
        return settings;
    }

    private async Task<DigestGatherResult> GatherAsync(string cadence, DateTimeOffset now)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now)).RunCadenceAsync(cadence);
    }

    private async Task<DigestGatherResult> RunNowAsync(string cadence, DateTimeOffset now)
    {
        await using var ctx = fixture.CreateContext();
        var gatherer = new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now));
        return await new DevDigestRunner(gatherer).RunNowAsync(cadence);
    }

    [Fact]
    public async Task RunNow_GathersAPeriodThatTheScheduleHasAlreadyRecorded()
    {
        // The scheduled pass already recorded today's period with nothing to send.
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, At(10))).Status);
        var pageSend = await HeldChangeAsync(DigestCadence.Daily);
        Assert.Equal(DigestGatherStatus.AlreadyDone, (await GatherAsync(DigestCadence.Daily, At(10))).Status);

        var result = await RunNowAsync(DigestCadence.Daily, At(10));

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        Assert.Equal(1, result.Recipients);
        await using var verify = fixture.CreateContext();
        var run = await verify.NotificationDigestRuns.SingleAsync(
            r => r.Cadence == DigestCadence.Daily && r.PeriodDate == new DateOnly(2032, 3, 10));
        Assert.Equal(result.SendId, run.NotificationSendId);
        var item = await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == pageSend);
        Assert.NotNull(item.DigestRecipientId);
    }

    [Fact]
    public async Task RunNow_Daily_KeepsTheWeeklyRuns_AndLeavesWeeklyItemsHeld()
    {
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Weekly, At(15))).Status);
        var weeklySend = await HeldChangeAsync(DigestCadence.Weekly);

        var result = await RunNowAsync(DigestCadence.Daily, At(15));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.NotificationDigestRuns.CountAsync(
            r => r.Cadence == DigestCadence.Weekly && r.PeriodDate.Year == 2032));
        Assert.Null((await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == weeklySend)).DigestRecipientId);
    }

    [Fact]
    public async Task RunNow_ForgetsOnlyThePeriodItGathers_NotEarlierPeriodsOfTheSameCadence()
    {
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, At(5))).Status);
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, At(6))).Status);

        await RunNowAsync(DigestCadence.Daily, At(6));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.NotificationDigestRuns.AnyAsync(
            r => r.Cadence == DigestCadence.Daily && r.PeriodDate == new DateOnly(2032, 3, 5)));
        Assert.Equal(1, await verify.NotificationDigestRuns.CountAsync(
            r => r.Cadence == DigestCadence.Daily && r.PeriodDate == new DateOnly(2032, 3, 6)));
    }

    [Theory]
    [InlineData("Immediate")]
    [InlineData("Monthly")]
    public async Task RunNow_WithACadenceThatIsNotASummary_ThrowsAndForgetsNoRun(string cadence)
    {
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, At(20))).Status);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RunNowAsync(cadence, At(20)));

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.NotificationDigestRuns.CountAsync(
            r => r.Cadence == DigestCadence.Daily && r.PeriodDate == new DateOnly(2032, 3, 20)));
    }
}
