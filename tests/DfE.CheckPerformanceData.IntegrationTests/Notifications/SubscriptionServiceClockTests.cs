using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The time a signed-in follow or join is recorded at comes from the injected clock, so a test can
/// pin it. Separate from the idempotency tests, which do not care what the time is.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionServiceClockTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Pinned = new(2044, 2, 3, 4, 5, 6, TimeSpan.Zero);

    private readonly string _userSub = $"dsi-clock-{Guid.NewGuid():N}";
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _listId = Guid.NewGuid();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private SubscriberIdentity Identity() => new()
    {
        UserSub = _userSub, Email = "Clock.Test@School.TEST", DisplayName = "Clock Test",
        OrganisationName = "Test School", Ukprn = "10001234"
    };

    public async Task InitializeAsync()
    {
        var slug = _pageId.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"clock-test-{slug}", Title = "Clock page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = $"clock-{_listId:N}"[..30], Name = "Clock list", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow, NameCollection = NameCollection.None
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers.Where(s => s.UserSub == _userSub).Select(s => s.Id).ToListAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task FollowPage_RecordsTheInjectedClockTime()
    {
        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service(), clock: new FixedClock(Pinned)).FollowPageAsync(Identity(), _pageId));
        }

        await using var verify = fixture.CreateContext();
        var row = await verify.PageSubscriptions.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(Pinned.UtcDateTime, row.CreatedAtUtc);
    }

    [Fact]
    public async Task JoinList_RecordsTheInjectedClockTime()
    {
        string key;
        await using (var seed = fixture.CreateContext())
        {
            key = (await seed.MailingLists.SingleAsync(l => l.Id == _listId)).Key;
        }

        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service(), clock: new FixedClock(Pinned)).JoinListAsync(Identity(), key);
        }

        await using var verify = fixture.CreateContext();
        var row = await verify.ListSubscriptions.SingleAsync(s => s.MailingListId == _listId);
        Assert.Equal(Pinned.UtcDateTime, row.CreatedAtUtc);
    }

    [Fact]
    public async Task ANewSignedInSubscriber_IsStampedWithTheInjectedClockTime()
    {
        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service(), clock: new FixedClock(Pinned)).FollowPageAsync(Identity(), _pageId));
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal(Pinned.UtcDateTime, subscriber.CreatedAtUtc);
        Assert.Equal(Pinned.UtcDateTime, subscriber.ConfirmedAtUtc);
        Assert.Equal(Pinned.UtcDateTime, subscriber.LastSeenAtUtc);
    }

    [Fact]
    public async Task AnExistingSignedInSubscriber_IsSeenAtTheInjectedClockTime()
    {
        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).FollowPageAsync(Identity(), _pageId);
        }

        var later = Pinned.AddDays(1);
        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service(), clock: new FixedClock(later)).FollowPageAsync(Identity(), _pageId);
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal(later.UtcDateTime, subscriber.LastSeenAtUtc);
    }
}
