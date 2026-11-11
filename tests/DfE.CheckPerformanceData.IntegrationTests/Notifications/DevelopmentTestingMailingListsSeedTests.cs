using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The mailing lists the Email sign-up test page joins are put back as shipped every time the
/// development data is seeded, as the test pages themselves are. A tester can rename, close or
/// delete one to try those flows and get it back on the next start. Members are left alone.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DevelopmentTestingMailingListsSeedTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly string[] Keys = DevelopmentTestingMailingLists.All.Select(l => l.Key).ToArray();
    private readonly List<Guid> _subscriberIds = [];

    public Task InitializeAsync() => RemoveAsync();

    public async Task DisposeAsync()
    {
        await RemoveAsync();
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
    }

    private async Task RemoveAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.MailingLists.IgnoreQueryFilters().Where(l => Keys.Contains(l.Key)).Select(l => l.Id).ToListAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => ids.Contains(s.MailingListId)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => ids.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private async Task SeedAsync()
    {
        await using var ctx = fixture.CreateContext();
        await SeedDevelopmentTestingMailingLists.ExecuteSeedAsync(ctx);
    }

    private async Task<List<MailingList>> ListsAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.MailingLists.IgnoreQueryFilters().AsNoTracking().Where(l => Keys.Contains(l.Key)).ToListAsync();
    }

    [Fact]
    public async Task Seeding_CreatesEveryList_AsShipped()
    {
        await SeedAsync();

        var lists = await ListsAsync();
        Assert.Equal(Keys.Order(), lists.Select(l => l.Key).Order());
        foreach (var shipped in DevelopmentTestingMailingLists.All)
        {
            var list = lists.Single(l => l.Key == shipped.Key);
            Assert.Equal(shipped.Name, list.Name);
            Assert.Equal(shipped.Description, list.Description);
            Assert.Equal(shipped.IsActive, list.IsActive);
            Assert.Equal(shipped.NameCollection, list.NameCollection);
            Assert.Null(list.DeletedAtUtc);
        }
    }

    [Fact]
    public async Task SeedingTwice_DoesNotDuplicateAList()
    {
        await SeedAsync();
        await SeedAsync();

        Assert.Equal(Keys.Length, (await ListsAsync()).Count);
    }

    [Fact]
    public async Task Seeding_PutsBackAListATesterRenamedClosedOrDeleted()
    {
        await SeedAsync();
        var open = DevelopmentTestingMailingLists.All.First(l => l.IsActive);
        var closed = DevelopmentTestingMailingLists.All.First(l => !l.IsActive);
        await using (var ctx = fixture.CreateContext())
        {
            var a = await ctx.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Key == open.Key);
            a.Name = "Renamed by a tester";
            a.IsActive = false;
            a.NameCollection = NameCollection.Optional;
            a.DeletedAtUtc = DateTime.UtcNow;
            a.DeletedBy = "tester";
            var b = await ctx.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Key == closed.Key);
            b.IsActive = true;
            await ctx.SaveChangesAsync();
        }

        await SeedAsync();

        var lists = await ListsAsync();
        var restored = lists.Single(l => l.Key == open.Key);
        Assert.Equal(open.Name, restored.Name);
        Assert.True(restored.IsActive);
        Assert.Equal(open.NameCollection, restored.NameCollection);
        Assert.Null(restored.DeletedAtUtc);
        Assert.Null(restored.DeletedBy);
        Assert.False(lists.Single(l => l.Key == closed.Key).IsActive);
    }

    [Fact]
    public async Task Seeding_KeepsTheMembersAListAlreadyHas()
    {
        await SeedAsync();
        var open = DevelopmentTestingMailingLists.All.First(l => l.IsActive);
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        await using (var ctx = fixture.CreateContext())
        {
            var list = await ctx.MailingLists.SingleAsync(l => l.Key == open.Key);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, EmailNormalised = $"{subscriberId:N}@school.test", Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = list.Id, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await SeedAsync();

        await using var check = fixture.CreateContext();
        Assert.True(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriberId));
    }
}
