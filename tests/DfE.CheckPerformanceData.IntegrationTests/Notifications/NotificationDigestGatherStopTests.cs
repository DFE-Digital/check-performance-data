using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A summary's recipients and counts are the items the gather actually took. A person who
/// unfollows, or a send an editor stops, after the gather read the items but before it pointed
/// them, leaves no recipient row that would later be skipped as "nothing to send". Every test uses
/// its own date in 2034, so runs never collide with the other gather tests.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDigestGatherStopTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _createdTemplateIds = [];

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // 08:05 UTC is after the 08:00 London due time in March.
    private static DateTimeOffset At(int day) => new(2034, 3, day, 8, 5, 0, TimeSpan.Zero);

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
        var runs = await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2034).ToListAsync();
        var sendIds = runs.Where(r => r.NotificationSendId != null).Select(r => r.NotificationSendId!.Value).ToList();
        sendIds.AddRange(await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync());
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2034).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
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
            Id = id, Segment = slug, Path = $"digest-stop-{slug}", Title = "Digest stop page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> DailySubscriberFollowingAsync(Guid pageId)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            DigestCadence = DigestCadence.Daily
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> ChangeAsync(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            pageId, "Page updated", null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
    }

    private static ISettingService Settings()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(8);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(1);
        return settings;
    }

    private async Task<DigestGatherResult> GatherAsync(DateTimeOffset now, Func<Task> beforeItemsPointed)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now))
        {
            BeforeItemsPointed = beforeItemsPointed
        }.RunCadenceAsync(DigestCadence.Daily);
    }

    [Fact]
    public async Task AnUnfollowAfterTheRead_DropsThatPersonsRow_AndTheCountsFollow()
    {
        var page = await PageAsync();
        var stays = await DailySubscriberFollowingAsync(page);
        var leaves = await DailySubscriberFollowingAsync(page);
        await ChangeAsync(page);

        var result = await GatherAsync(At(14), async () =>
        {
            // The unfollow deletes the subscription and, through it, the held item.
            await using var other = fixture.CreateContext();
            await other.PageSubscriptions.Where(s => s.SubscriberId == leaves).ExecuteDeleteAsync();
        });

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        Assert.Equal(1, result.Recipients);
        Assert.Equal(1, result.Items);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == result.SendId);
        Assert.Equal(1, send.RecipientCount);
        Assert.Null(send.CompletedAtUtc);
        var rows = await verify.NotificationSendRecipients.Where(r => r.NotificationSendId == send.Id).ToListAsync();
        Assert.Equal([stays], rows.Select(r => r.SubscriberId!.Value));
        var audit = await verify.AuditEntries.SingleAsync(a => a.EntityId == send.Id.ToString() && a.Action == "Queue");
        Assert.Contains("\"recipientCount\":1", audit.NewValues);
    }

    [Fact]
    public async Task AStopAfterTheRead_LeavesNoRowToSkip_AndTheEmptySummaryIsComplete()
    {
        var page = await PageAsync();
        await DailySubscriberFollowingAsync(page);
        var change = await ChangeAsync(page);

        var result = await GatherAsync(At(15), async () =>
        {
            await using var other = fixture.CreateContext();
            await other.NotificationSends.Where(s => s.Id == change)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow));
        });

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        Assert.Equal(0, result.Recipients);
        Assert.Equal(0, result.Items);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == result.SendId);
        Assert.Equal(0, send.RecipientCount);
        Assert.NotNull(send.CompletedAtUtc);
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r => r.NotificationSendId == send.Id));
        Assert.False(await verify.NotificationDigestItems.AnyAsync(i => i.NotificationSendId == change && i.DigestRecipientId != null));
    }

    [Fact]
    public async Task NothingStopped_EveryReadItemIsTaken()
    {
        var page = await PageAsync();
        await DailySubscriberFollowingAsync(page);
        await DailySubscriberFollowingAsync(page);
        await ChangeAsync(page);

        var result = await GatherAsync(At(16), () => Task.CompletedTask);

        Assert.Equal(2, result.Recipients);
        Assert.Equal(2, result.Items);
    }
}
