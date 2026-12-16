using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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
        var rowId = await SummaryRowAsync();
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationDigestItems.Where(i => i.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.DigestRecipientId, rowId));
    }

    // A summary send with one recipient row, for an item to point at.
    private async Task<Guid> SummaryRowAsync()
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
        return row.Id;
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

    [Fact]
    public async Task Stop_WhileAGatherTakesTheItem_LeavesTheGatheredRowAlone()
    {
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();
        var summaryRowId = await SummaryRowAsync();

        // A gather has taken the item and has not committed yet.
        await using var gather = new NpgsqlConnection(fixture.ConnectionString);
        await gather.OpenAsync();
        await using var transaction = await gather.BeginTransactionAsync();
        await using (var take = new NpgsqlCommand(
            "UPDATE notification_digest_items SET digest_recipient_id = @row WHERE notification_send_id = @send",
            gather, transaction))
        {
            take.Parameters.AddWithValue("row", summaryRowId);
            take.Parameters.AddWithValue("send", sendId);
            Assert.Equal(1, await take.ExecuteNonQueryAsync());
        }

        var stop = Task.Run(async () =>
        {
            await using var ctx = fixture.CreateContext();
            return await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
        });
        // Wait until a backend is blocked on a lock, which is the stop reaching the item the gather
        // holds, instead of guessing how long that takes. The stop must still be running.
        await WaitForABlockedBackendAsync();
        Assert.False(stop.IsCompleted);
        await transaction.CommitAsync();
        var outcome = await stop;

        // The change went into the summary, so the stop cannot take it back.
        Assert.Equal(SendStopResult.Stopped, outcome.Result);
        Assert.Equal(0, outcome.Stopped);
        await using var verify = fixture.CreateContext();
        var item = await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == sendId);
        Assert.Equal(summaryRowId, item.DigestRecipientId);
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotificationRecipientStates.HeldForDigest, row.SkipReason);
    }

    private async Task WaitForABlockedBackendAsync()
    {
        await using var probe = new NpgsqlConnection(fixture.ConnectionString);
        await probe.OpenAsync();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()",
                probe);
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) > 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.Fail("The stop never blocked on the item the gather holds, so the lock order was not exercised.");
    }
}
