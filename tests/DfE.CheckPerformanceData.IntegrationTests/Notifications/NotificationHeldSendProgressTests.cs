using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A change held for a summary that has not been built yet is still waiting. The send history and
/// the statistics page must not call such a send Finished, and an admin must be able to stop it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationHeldSendProgressTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _digestSendIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"held-progress-{slug}", Title = "Held progress page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        sendIds.AddRange(_digestSendIds);
        await ctx.NotificationDigestItems.Where(i => sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private async Task FollowerAsync(string cadence)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            DigestCadence = cadence
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<Guid> EnqueueAsync()
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null))!.Value;
    }

    // Points every item of the send at a summary row, as the gather does.
    private async Task GatherAllAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        var digestSendId = Guid.NewGuid();
        _digestSendIds.Add(digestSendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = digestSendId, Kind = "DailyDigest", Subject = "Summary", CreatedAtUtc = DateTime.UtcNow
        });
        var row = new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = digestSendId, Status = "Pending", CreatedAtUtc = DateTime.UtcNow
        };
        ctx.NotificationSendRecipients.Add(row);
        await ctx.SaveChangesAsync();
        await ctx.NotificationDigestItems.Where(i => i.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.DigestRecipientId, row.Id));
    }

    private async Task<NotificationSendProgress> StatsProgressAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        var rows = await new NotificationStatsService(ctx).GetRecentSendsAsync(
            NotificationStatsWindow.Resolve("90d", null, null, DateTime.UtcNow.AddDays(1)), limit: 500);
        var row = Assert.Single(rows, r => r.SendId == sendId);
        return NotificationSendProgresses.Derive(
            row.Cancelled ? DateTime.UtcNow : null, row.Pending, row.InFlight,
            row.Delivery.Attempted + row.Skipped, row.HeldWaiting);
    }

    [Fact]
    public async Task EveryoneHeld_NotYetGathered_IsWaitingAndCanBeStopped()
    {
        await FollowerAsync("Daily");
        await FollowerAsync("Weekly");
        var sendId = await EnqueueAsync();

        await using var ctx = fixture.CreateContext();
        var summary = await new NotificationSendHistory(ctx).GetAsync(sendId);

        Assert.NotNull(summary);
        Assert.Equal(2, summary!.Counts.HeldWaiting);
        Assert.Equal(NotificationSendProgress.Queued, summary.Progress);
        Assert.True(summary.CanBeStopped);
        Assert.Equal(summary.Progress, await StatsProgressAsync(sendId));
    }

    [Fact]
    public async Task EveryoneHeld_Gathered_IsFinishedAndCannotBeStopped()
    {
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();
        await GatherAllAsync(sendId);

        await using var ctx = fixture.CreateContext();
        var summary = await new NotificationSendHistory(ctx).GetAsync(sendId);

        Assert.NotNull(summary);
        Assert.Equal(0, summary!.Counts.HeldWaiting);
        Assert.Equal(1, summary.Counts.Held);
        Assert.Equal(NotificationSendProgress.Finished, summary.Progress);
        Assert.False(summary.CanBeStopped);
        Assert.Equal(summary.Progress, await StatsProgressAsync(sendId));
    }

    [Fact]
    public async Task EveryoneHeld_Stopped_DropsTheChangeAndReadsStopped()
    {
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();

        await using (var stop = fixture.CreateContext())
        {
            var outcome = await new NotificationOutbox(stop).CancelAsync(sendId, "admin");
            Assert.Equal(SendStopResult.Stopped, outcome.Result);
            Assert.Equal(1, outcome.Stopped);
        }

        await using var ctx = fixture.CreateContext();
        var summary = await new NotificationSendHistory(ctx).GetAsync(sendId);
        Assert.Equal(NotificationSendProgress.Stopped, summary!.Progress);
        Assert.False(summary.CanBeStopped);
        Assert.Equal(0, summary.Counts.HeldWaiting);
    }
}
