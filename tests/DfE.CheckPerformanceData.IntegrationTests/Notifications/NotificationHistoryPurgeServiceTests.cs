using System.Data.Common;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting old send headers and old subscription events. The dangerous mistakes are deleting a
/// send that is not finished, or one that still has recipient rows or digest items (both keys
/// cascade, so the delete would take them too). The cutoff is many years in the past, so no other
/// test's data can match it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationHistoryPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Cutoff = new(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly List<Guid> _sendIds = [];
    private readonly List<long> _eventIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _followIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationDigestItems.Where(i => _sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriptionEvents.Where(e => _eventIds.Contains(e.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _followIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.IgnoreQueryFilters().Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedSendAsync(
        DateTime? completedAtUtc, DateTime? cancelledAtUtc = null, params string[] recipientStatuses)
    {
        var id = Guid.NewGuid();
        _sendIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", Subject = "Old send", CreatedAtUtc = Cutoff.AddYears(-1),
            RecipientCount = recipientStatuses.Length, CompletedAtUtc = completedAtUtc,
            CancelledAtUtc = cancelledAtUtc
        });
        foreach (var status in recipientStatuses)
        {
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = id, Status = status, CreatedAtUtc = Cutoff.AddYears(-1)
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<long> SeedEventAsync(DateTime occurredAtUtc)
    {
        await using var ctx = fixture.CreateContext();
        var e = new SubscriptionEvent
        {
            Kind = "Added", Target = "Page", PageNodeId = Guid.NewGuid(), Source = "user", OccurredAtUtc = occurredAtUtc
        };
        ctx.SubscriptionEvents.Add(e);
        await ctx.SaveChangesAsync();
        _eventIds.Add(e.Id);
        return e.Id;
    }

    private async Task<bool> SendExistsAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSends.AnyAsync(s => s.Id == id);
    }

    private async Task<bool> EventExistsAsync(long id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriptionEvents.AnyAsync(e => e.Id == id);
    }

    private async Task<(int Sends, int Events)> PurgeAsync(int batchSize = 1000, DateTime? cutoffUtc = null)
    {
        await using var ctx = fixture.CreateContext();
        var result = await new NotificationHistoryPurgeService(ctx, batchSize).PurgeAsync(cutoffUtc ?? Cutoff);
        return (result.Sends, result.Events);
    }

    [Fact]
    public async Task Purge_DeletesASendThatFinishedBeforeTheCutoff_AndHasNoRowsLeft()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1));

        var (sends, _) = await PurgeAsync();

        Assert.Equal(1, sends);
        Assert.False(await SendExistsAsync(old));
    }

    [Fact]
    public async Task Purge_DeletesASendStoppedBeforeTheCutoff_ThatNeverFinished()
    {
        var stopped = await SeedSendAsync(completedAtUtc: null, cancelledAtUtc: Cutoff.AddDays(-1));

        await PurgeAsync();

        Assert.False(await SendExistsAsync(stopped));
    }

    [Fact]
    public async Task Purge_KeepsASendThatFinishedAfterTheCutoff()
    {
        var recent = await SeedSendAsync(Cutoff.AddDays(1));
        var recentlyStopped = await SeedSendAsync(completedAtUtc: null, cancelledAtUtc: Cutoff.AddDays(1));

        await PurgeAsync();

        Assert.True(await SendExistsAsync(recent));
        Assert.True(await SendExistsAsync(recentlyStopped));
    }

    [Fact]
    public async Task Purge_KeepsAnOldSendThatHasNotFinished()
    {
        var open = await SeedSendAsync(completedAtUtc: null);

        await PurgeAsync();

        Assert.True(await SendExistsAsync(open));
    }

    // The recipient rows of a send cascade from it. A send whose rows the recipient purge has not
    // deleted (one still waiting, say) keeps its header, and the rows stay.
    [Fact]
    public async Task Purge_KeepsAnOldFinishedSend_ThatStillHasARecipientRow_AndTheRow()
    {
        var withRow = await SeedSendAsync(Cutoff.AddDays(-1), recipientStatuses: "Sent");

        await PurgeAsync();

        Assert.True(await SendExistsAsync(withRow));
        await using var ctx = fixture.CreateContext();
        Assert.Equal(1, await ctx.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == withRow));
    }

    [Fact]
    public async Task Purge_KeepsAnOldFinishedSend_ThatADigestItemStillPointsAt()
    {
        var held = await SeedSendAsync(Cutoff.AddDays(-1));
        var pageId = Guid.NewGuid();
        var subscriberId = Guid.NewGuid();
        var followId = Guid.NewGuid();
        _pageIds.Add(pageId);
        _subscriberIds.Add(subscriberId);
        _followIds.Add(followId);
        await using (var ctx = fixture.CreateContext())
        {
            var slug = pageId.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = pageId, Segment = slug, Path = $"history-purge-{slug}", Title = "History purge page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = followId, SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationDigestItems.Add(new NotificationDigestItem
            {
                Id = Guid.NewGuid(), NotificationSendId = held, PageSubscriptionId = followId,
                CreatedAtUtc = Cutoff.AddYears(-1)
            });
            await ctx.SaveChangesAsync();
        }

        await PurgeAsync();

        Assert.True(await SendExistsAsync(held));
    }

    [Fact]
    public async Task Purge_DeletesSubscriptionEventsOlderThanTheCutoff_AndKeepsNewerOnes()
    {
        var old = await SeedEventAsync(Cutoff.AddDays(-1));
        var recent = await SeedEventAsync(Cutoff.AddDays(1));

        var (_, events) = await PurgeAsync();

        Assert.Equal(1, events);
        Assert.False(await EventExistsAsync(old));
        Assert.True(await EventExistsAsync(recent));
    }

    // The audit table cannot be cleaned up, so this test uses a cutoff of its own and reads only
    // the entries that name it.
    [Fact]
    public async Task Purge_WritesAnAuditEntryWithTheCounts_AndNoneWhenNothingWasDeleted()
    {
        var cutoff = Cutoff.AddDays(-Random.Shared.Next(1000, 3000));
        await PurgeAsync(cutoffUtc: cutoff);
        Assert.Empty(await AuditForAsync(cutoff));

        await SeedSendAsync(cutoff.AddDays(-1));
        await SeedEventAsync(cutoff.AddDays(-2));
        await SeedEventAsync(cutoff.AddDays(-3));

        await PurgeAsync(cutoffUtc: cutoff);

        var entries = await AuditForAsync(cutoff);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, v => v.Contains("\"sends\":1", StringComparison.Ordinal));
        Assert.Contains(entries, v => v.Contains("\"events\":2", StringComparison.Ordinal));
    }

    private async Task<List<string>> AuditForAsync(DateTime cutoffUtc)
    {
        var stamp = $"\"cutoffUtc\":\"{cutoffUtc:yyyy-MM-ddTHH:mm:ss}Z\"";
        await using var ctx = fixture.CreateContext();
        var entries = await ctx.AuditEntries
            .Where(a => a.EntityId == "notification-history" && a.Action == "PurgeHistory")
            .Select(a => a.NewValues!)
            .ToListAsync();
        return entries.Where(v => v.Contains(stamp, StringComparison.Ordinal)).ToList();
    }

    [Fact]
    public async Task Purge_WorksInBatches_UntilEverythingOldIsGone()
    {
        for (var i = 0; i < 5; i++)
        {
            await SeedSendAsync(Cutoff.AddDays(-1 - i));
            await SeedEventAsync(Cutoff.AddDays(-1 - i));
        }

        var (sends, events) = await PurgeAsync(batchSize: 2);

        Assert.Equal(5, sends);
        Assert.Equal(5, events);
    }

    // Cancels the run as the second batch of events starts, as a worker stop would. The first
    // batch has committed by then.
    private sealed class CancelAtSecondEventBatch(CancellationTokenSource cts) : DbCommandInterceptor
    {
        private int _batches;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("DELETE FROM subscription_events", StringComparison.Ordinal)
                && ++_batches == 2)
            {
                cts.Cancel();
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Purge_StoppedBetweenBatches_KeepsTheFirstBatchDeleted_AndLeavesTheRestForTheNextRun()
    {
        var ids = new List<long>();
        for (var i = 0; i < 5; i++) ids.Add(await SeedEventAsync(Cutoff.AddDays(-1 - i)));
        using var cts = new CancellationTokenSource();

        await using (var ctx = fixture.CreateRetryingContext(new CancelAtSecondEventBatch(cts)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new NotificationHistoryPurgeService(ctx, batchSize: 2).PurgeAsync(Cutoff, cts.Token));
        }

        await using (var check = fixture.CreateContext())
        {
            Assert.Equal(3, await check.SubscriptionEvents.CountAsync(e => ids.Contains(e.Id)));
        }

        var (_, events) = await PurgeAsync();
        Assert.Equal(3, events);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Purge_WithABatchSizeBelowOne_Throws(int batchSize)
    {
        await using var ctx = fixture.CreateContext();

        Assert.Throws<ArgumentOutOfRangeException>(() => new NotificationHistoryPurgeService(ctx, batchSize));
    }
}
