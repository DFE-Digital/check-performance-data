using System.Data.Common;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Stopping every subscription is several statements: page follows, list memberships and the
/// confirm links. They run as one unit, so a failure part-way leaves nothing half done.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionRemovalTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _listId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"removal-{slug}", Title = "Removal test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = $"rem-{_listId:N}"[..30], Name = $"Removal {_listId:N}", CreatedAtUtc = DateTime.UtcNow
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = $"removal-{_subscriberId:N}@school.test", Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, MailingListId = _listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents.Where(e => e.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => l.Id == _listId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(n => n.Id == _pageId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task RemovingEverything_WhenTheListStepFails_KeepsThePageFollowsToo()
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure())
            .AddInterceptors(new FailOnListDeleteInterceptor())
            .Options;

        await using (var ctx = new PortalDbContext(options, new FakeCurrentUserService()))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => SubscriptionRemoval.RemoveAsync(
                ctx, s => s.Id == _subscriberId, null, null, CancellationToken.None));
        }

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
        Assert.True(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
    }

    [Fact]
    public async Task RemovingEverything_RemovesPagesAndLists_AndCountsBoth()
    {
        await using var ctx = fixture.CreateContext();

        var removed = await SubscriptionRemoval.RemoveAsync(
            ctx, s => s.Id == _subscriberId, null, null, CancellationToken.None);

        Assert.Equal(2, removed);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
    }

    // A failure that is not transient, so no retry hides it: the list delete always fails.
    private sealed class FailOnListDeleteInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("DELETE FROM list_subscriptions", StringComparison.Ordinal))
                throw new InvalidOperationException("forced failure on the list step (test)");
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
