using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The gather turns the page changes held for summary subscribers into one summary send for each
/// cadence: one recipient row for each address, every item pointing at its address's row. A run is
/// recorded for each cadence and London date, so a second pass or a second replica writes nothing.
/// Every test uses its own dates in 2031 so runs never collide; the clock is a fake.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDigestGatherTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _createdTemplateIds = [];

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // 08:05 UTC on the given day is after the 08:00 due time in London in March and early April.
    private static DateTimeOffset At(int month, int day, int hour = 8, int minute = 5) =>
        new(2031, month, day, hour, minute, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var seed = new EmailTemplateService(ctx, null, new FakeClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var before = await ctx.EmailTemplates.Select(t => t.Id).ToListAsync();
        await seed.EnsureSystemTemplatesAsync();
        _createdTemplateIds.AddRange(
            (await ctx.EmailTemplates.Select(t => t.Id).ToListAsync()).Except(before));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var runs = await ctx.NotificationDigestRuns
            .Where(r => r.PeriodDate.Year == 2031 || r.PeriodDate.Year == 2025).ToListAsync();
        var digestSendIds = runs.Where(r => r.NotificationSendId != null).Select(r => r.NotificationSendId!.Value).ToList();
        var pageSendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        var sendIds = digestSendIds.Concat(pageSendIds).ToList();
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2031 || r.PeriodDate.Year == 2025).ExecuteDeleteAsync();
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

    private async Task<Guid> PageAsync()
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        _pageIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"digest-gather-{slug}", Title = "Digest gather page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SubscriberAsync(string cadence, string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            DigestCadence = cadence
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task FollowAsync(Guid subscriberId, Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>Queues a page-change send for the page, the way a publish does.</summary>
    private async Task<Guid> ChangeAsync(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            pageId, "Page updated", null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
    }

    private static ISettingService Settings(int hour = 8, int weekday = 1)
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(hour);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(weekday);
        return settings;
    }

    private async Task<DigestGatherResult> GatherAsync(string cadence, DateTimeOffset now)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now))
            .RunCadenceAsync(cadence);
    }

    private async Task<Guid> LiveVersionIdAsync(string templateKey)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplate.Key == templateKey && v.DeletedAtUtc == null)
            .Select(v => v.Id).SingleAsync();
    }

    private async Task<List<NotificationDigestItem>> ItemsAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationDigestItems.Where(i => i.NotificationSendId == sendId).ToListAsync();
    }

    private async Task<int> RunCountAsync(string cadence, int month, int day)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationDigestRuns
            .CountAsync(r => r.Cadence == cadence && r.PeriodDate == new DateOnly(2031, month, day));
    }

    [Fact]
    public async Task Gather_Daily_OneSendOneRowPerAddress_ItemsPointedAtTheirRow()
    {
        var a = await SubscriberAsync("Daily");
        var b = await SubscriberAsync("Daily");
        var page1 = await PageAsync();
        var page2 = await PageAsync();
        await FollowAsync(a, page1); await FollowAsync(a, page2); await FollowAsync(b, page1);
        var send1 = await ChangeAsync(page1);
        var send2 = await ChangeAsync(page2);

        var result = await GatherAsync(DigestCadence.Daily, At(3, 11));

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == result.SendId);
        Assert.Equal(NotificationSendKinds.DailyDigest, send.Kind);
        Assert.Null(send.RuleKey);
        Assert.Null(send.PageNodeId);
        Assert.Equal(2, send.RecipientCount);
        Assert.Equal(await LiveVersionIdAsync("digest-daily"), send.EmailTemplateVersionId);

        var rows = await verify.NotificationSendRecipients.Where(r => r.NotificationSendId == send.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Pending", r.Status));
        var rowA = rows.Single(r => r.SubscriberId == a);
        var rowB = rows.Single(r => r.SubscriberId == b);

        var items = await verify.NotificationDigestItems
            .Where(i => i.NotificationSendId == send1 || i.NotificationSendId == send2).ToListAsync();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.NotNull(i.DigestRecipientId));
        var subscriptionOwner = await verify.PageSubscriptions
            .Where(s => _subscriberIds.Contains(s.SubscriberId)).ToDictionaryAsync(s => s.Id, s => s.SubscriberId);
        Assert.All(items, i => Assert.Equal(
            subscriptionOwner[i.PageSubscriptionId] == a ? rowA.Id : rowB.Id, i.DigestRecipientId));
        // The change keeps its page and its change time: the summary shows both.
        var originals = await verify.NotificationSends.Where(s => s.Id == send1 || s.Id == send2).ToListAsync();
        Assert.Equivalent(new[] { page1, page2 }, originals.Select(o => o.PageNodeId!.Value).ToArray());
        // The gather runs at a 2031 time, so an item stamped by the gather would not match its send.
        var changedAt = originals.ToDictionary(o => o.Id, o => o.CreatedAtUtc);
        Assert.All(items, i => Assert.Equal(changedAt[i.NotificationSendId], i.CreatedAtUtc));
        var run = await verify.NotificationDigestRuns.SingleAsync(r => r.Cadence == "Daily" && r.PeriodDate == new DateOnly(2031, 3, 11));
        Assert.Equal(send.Id, run.NotificationSendId);
    }

    [Fact]
    public async Task Gather_Weekly_TakesOnlyWeekly_AndUsesTheWeeklyTemplate()
    {
        var weekly = await SubscriberAsync("Weekly");
        var daily = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(weekly, page); await FollowAsync(daily, page);
        var pageSend = await ChangeAsync(page);

        var result = await GatherAsync(DigestCadence.Weekly, At(4, 7));

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == result.SendId);
        Assert.Equal(NotificationSendKinds.WeeklyDigest, send.Kind);
        Assert.Equal(await LiveVersionIdAsync("digest-weekly"), send.EmailTemplateVersionId);
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == send.Id);
        Assert.Equal(weekly, row.SubscriberId);
        var items = await ItemsAsync(pageSend);
        Assert.Single(items, i => i.DigestRecipientId == row.Id);
        Assert.Single(items, i => i.DigestRecipientId == null);
    }

    [Fact]
    public async Task Gather_Daily_LeavesWeeklyItems()
    {
        var weekly = await SubscriberAsync("Weekly");
        var page = await PageAsync();
        await FollowAsync(weekly, page);
        var pageSend = await ChangeAsync(page);

        var result = await GatherAsync(DigestCadence.Daily, At(3, 12));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        Assert.Null((await ItemsAsync(pageSend)).Single().DigestRecipientId);
    }

    [Fact]
    public async Task Gather_Daily_IncludesSomeoneWhoSwitchedBackToImmediate()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        var pageSend = await ChangeAsync(page);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == person)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.DigestCadence, "Immediate"));
        }

        var result = await GatherAsync(DigestCadence.Daily, At(3, 13));

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        Assert.NotNull((await ItemsAsync(pageSend)).Single().DigestRecipientId);
    }

    [Fact]
    public async Task Gather_RunTwice_SecondPassWritesNothing()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        await ChangeAsync(page);
        var first = await GatherAsync(DigestCadence.Daily, At(3, 14));
        var later = await ChangeAsync(page);

        var second = await GatherAsync(DigestCadence.Daily, At(3, 14, 9, 30));

        Assert.Equal(DigestGatherStatus.Queued, first.Status);
        Assert.Equal(DigestGatherStatus.AlreadyDone, second.Status);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await RunCountAsync("Daily", 3, 14));
        Assert.Equal(1, await verify.NotificationSends.CountAsync(s => s.Id == first.SendId));
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == first.SendId));
        // A change queued after the run waits for the next period.
        Assert.Null((await ItemsAsync(later)).Single().DigestRecipientId);
        Assert.Equal(1, await verify.NotificationSends.CountAsync(s => s.Kind == NotificationSendKinds.DailyDigest
            && verify.NotificationDigestRuns.Any(r => r.NotificationSendId == s.Id && r.PeriodDate.Year == 2031)));
    }

    [Fact]
    public async Task Gather_TwoReplicasAtOnce_OneDigest()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        await ChangeAsync(page);
        var meet = new MeetAtCommandInterceptor("notification_digest_runs", parties: 2, TimeSpan.FromSeconds(15));
        await using var ctxA = fixture.CreateRetryingContext(meet);
        await using var ctxB = fixture.CreateRetryingContext(meet);
        var clock = new FakeClock(At(3, 15));

        var results = await Task.WhenAll(
            new NotificationDigestGatherer(ctxA, Settings(), clock).RunCadenceAsync(DigestCadence.Daily),
            new NotificationDigestGatherer(ctxB, Settings(), clock).RunCadenceAsync(DigestCadence.Daily));

        Assert.True(meet.Arrived >= 2, "both replicas read the run table before either wrote");
        Assert.Equal(1, results.Count(r => r.Status == DigestGatherStatus.Queued));
        Assert.Equal(1, results.Count(r => r.Status == DigestGatherStatus.AlreadyDone));
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await RunCountAsync("Daily", 3, 15));
        var run = await verify.NotificationDigestRuns.SingleAsync(r => r.PeriodDate == new DateOnly(2031, 3, 15));
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == run.NotificationSendId));
    }

    [Fact]
    public async Task Gather_NoItems_RecordsTheRun_AndWritesNoSend()
    {
        var result = await GatherAsync(DigestCadence.Daily, At(3, 16));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        Assert.Null(result.SendId);
        await using var verify = fixture.CreateContext();
        var run = await verify.NotificationDigestRuns.SingleAsync(r => r.PeriodDate == new DateOnly(2031, 3, 16));
        Assert.Null(run.NotificationSendId);
    }

    [Fact]
    public async Task Gather_IgnoresItemsOfAStoppedSend()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        var pageSend = await ChangeAsync(page);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == pageSend)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow));
        }

        var result = await GatherAsync(DigestCadence.Daily, At(3, 17));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        Assert.Null((await ItemsAsync(pageSend)).Single().DigestRecipientId);
    }

    [Fact]
    public async Task Gather_MarksTheOriginatingSendComplete_ButNotWhileAnImmediateRowIsPending()
    {
        var held = await SubscriberAsync("Daily");
        var live = await SubscriberAsync("Immediate");
        var onlyHeldPage = await PageAsync();
        var mixedPage = await PageAsync();
        await FollowAsync(held, onlyHeldPage);
        await FollowAsync(held, mixedPage); await FollowAsync(live, mixedPage);
        var heldSend = await ChangeAsync(onlyHeldPage);
        var mixedSend = await ChangeAsync(mixedPage);

        await GatherAsync(DigestCadence.Daily, At(3, 18));

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == heldSend)).CompletedAtUtc);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == mixedSend)).CompletedAtUtc);
    }

    [Fact]
    public async Task Gather_CompletesASendWhoseItemsWereAllDeleted_AndStillWritesNoDigest()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        var pageSend = await ChangeAsync(page);
        await using (var ctx = fixture.CreateContext())
        {
            // Unfollowing deletes the follow and, with it, the held item.
            await ctx.PageSubscriptions.Where(s => s.SubscriberId == person).ExecuteDeleteAsync();
        }
        Assert.Empty(await ItemsAsync(pageSend));

        var result = await GatherAsync(DigestCadence.Daily, At(3, 19));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == pageSend)).CompletedAtUtc);
    }

    [Fact]
    public async Task Gather_TemplateNotLive_HoldsTheItems_AndWritesNoRun()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        var pageSend = await ChangeAsync(page);

        // 2025 is before the seeded template versions were published, so none is live.
        var result = await GatherAsync(DigestCadence.Daily, new DateTimeOffset(2025, 3, 11, 8, 5, 0, TimeSpan.Zero));

        Assert.Equal(DigestGatherStatus.TemplateNotLive, result.Status);
        await using var verify = fixture.CreateContext();
        Assert.Equal(0, await verify.NotificationDigestRuns.CountAsync(r => r.PeriodDate.Year == 2025));
        Assert.Null((await ItemsAsync(pageSend)).Single().DigestRecipientId);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == pageSend)).CompletedAtUtc);
    }

    [Fact]
    public async Task Gather_TwoRowsOneAddress_OneRecipient()
    {
        var first = await SubscriberAsync("Daily", "shared-mailbox@school.test");
        var second = await SubscriberAsync("Daily", "shared-mailbox@school.test");
        var page1 = await PageAsync();
        var page2 = await PageAsync();
        await FollowAsync(first, page1);
        await FollowAsync(second, page2);
        var send1 = await ChangeAsync(page1);
        var send2 = await ChangeAsync(page2);

        var result = await GatherAsync(DigestCadence.Daily, At(3, 20));

        Assert.Equal(1, result.Recipients);
        Assert.Equal(2, result.Items);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == result.SendId);
        var items = await verify.NotificationDigestItems
            .Where(i => i.NotificationSendId == send1 || i.NotificationSendId == send2).ToListAsync();
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(row.Id, i.DigestRecipientId));
    }

    [Fact]
    public async Task Gather_BeforeTheDueTime_DoesNothing()
    {
        var person = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(person, page);
        await ChangeAsync(page);
        var first = await GatherAsync(DigestCadence.Daily, At(3, 21));
        var next = await ChangeAsync(page);

        // 07:00 the next morning: the due time of 08:00 has not come, so the period is still the 21st.
        var early = await GatherAsync(DigestCadence.Daily, At(3, 22, 7, 0));

        Assert.Equal(DigestGatherStatus.Queued, first.Status);
        Assert.Equal(DigestGatherStatus.AlreadyDone, early.Status);
        Assert.Null((await ItemsAsync(next)).Single().DigestRecipientId);
        Assert.Equal(0, await RunCountAsync("Daily", 3, 22));
    }

    [Fact]
    public async Task RunAsync_GathersBothCadences()
    {
        var weekly = await SubscriberAsync("Weekly");
        var daily = await SubscriberAsync("Daily");
        var page = await PageAsync();
        await FollowAsync(weekly, page); await FollowAsync(daily, page);
        await ChangeAsync(page);
        await using var ctx = fixture.CreateContext();

        var results = await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(At(4, 14)))
            .RunAsync();

        Assert.Equal([DigestCadence.Daily, DigestCadence.Weekly], results.Select(r => r.Cadence).ToArray());
        Assert.All(results, r => Assert.Equal(DigestGatherStatus.Queued, r.Status));
    }
}
