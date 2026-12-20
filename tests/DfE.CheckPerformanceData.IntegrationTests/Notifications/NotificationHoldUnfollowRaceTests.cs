using System.Data.Common;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A person who chose a summary unfollows the page after the send reads its audience and before it
/// writes the held change. The send still queues, and no held change is written for the follow
/// that no longer exists.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationHoldUnfollowRaceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"hold-race-{slug}", Title = "Hold race page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationDigestItems.Where(i => sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private async Task<Guid> FollowAsync(string cadence)
    {
        var id = Guid.NewGuid();
        var followId = Guid.NewGuid();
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
            Id = followId, SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return followId;
    }

    [Fact]
    public async Task Enqueue_UnfollowAfterTheAudienceIsRead_StillQueuesWithoutAnItem()
    {
        var goneFollow = await FollowAsync("Daily");
        var keptFollow = await FollowAsync("Daily");
        var unfollow = new UnfollowOnSubscriberLock(fixture.ConnectionString, goneFollow);

        await using var ctx = fixture.CreateRetryingContext(unfollow);
        var sendId = await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null);

        Assert.True(unfollow.Fired);
        Assert.NotNull(sendId);
        await using var verify = fixture.CreateContext();
        var item = Assert.Single(await verify.NotificationDigestItems
            .Where(i => i.NotificationSendId == sendId).ToListAsync());
        Assert.Equal(keptFollow, item.PageSubscriptionId);
    }

    [Fact]
    public async Task Enqueue_ATransientFaultOnTheItemInsert_RetriesAndWritesEverything()
    {
        var follow = await FollowAsync("Daily");
        var fault = new FailFirstCommandInterceptor("INSERT INTO notification_digest_items");

        await using var ctx = fixture.CreateRetryingContext(fault);
        var sendId = await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null);

        Assert.Equal(2, fault.Matches);
        await using var verify = fixture.CreateContext();
        Assert.True(await verify.NotificationSends.AnyAsync(s => s.Id == sendId));
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId));
        var item = Assert.Single(await verify.NotificationDigestItems
            .Where(i => i.NotificationSendId == sendId).ToListAsync());
        Assert.Equal(follow, item.PageSubscriptionId);
    }

    // Deletes one follow, on its own connection, the first time the enqueue locks its subscribers:
    // after the audience is read and before anything is written.
    private sealed class UnfollowOnSubscriberLock(string connectionString, Guid followId) : DbCommandInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Fired && command.CommandText.Contains("FROM subscribers", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR KEY SHARE", StringComparison.Ordinal))
            {
                Fired = true;
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var delete = new NpgsqlCommand("DELETE FROM page_subscriptions WHERE id = @id", connection);
                delete.Parameters.AddWithValue("id", followId);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }
}
