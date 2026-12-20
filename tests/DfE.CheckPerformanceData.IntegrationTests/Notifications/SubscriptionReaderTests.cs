using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionReaderTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(x => _subscriberIds.Contains(x.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(x => _subscriberIds.Contains(x.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(x => _subscriberIds.Contains(x.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private async Task<(Guid Id, string UserSub)> SeedSubscriberAsync()
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        var userSub = $"dsi-{id:N}";
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = userSub, EmailNormalised = $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return (id, userSub);
    }

    private async Task<Guid> SeedPageAsync()
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"reader-test-{slug}", Title = "Reader test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedListIdAsync()
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"reader-{id:N}"[..30], Name = "Reader test list", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private SubscriptionReader Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task SeedListAsync(string name, bool isActive)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"reader-{id:N}"[..30], Name = name, IsActive = isActive, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ListsForEditor_AreOpenListsOrderedByName_AndExcludeClosedOnes()
    {
        await SeedListAsync("Zebra updates", isActive: true);
        await SeedListAsync("Alpha updates", isActive: true);
        await SeedListAsync("Retired list", isActive: false);
        await using var ctx = fixture.CreateContext();

        var lists = await Sut(ctx).GetListsForEditorAsync();

        var names = lists.Where(l => l.Name is "Zebra updates" or "Alpha updates" or "Retired list")
            .Select(l => l.Name)
            .ToList();
        Assert.Equal(["Alpha updates", "Zebra updates"], names);
    }

    [Fact]
    public async Task IsFollowingPage_IsTrueOnlyForThePersonWhoFollows()
    {
        var pageId = await SeedPageAsync();
        var follower = await SeedSubscriberAsync();
        var other = await SeedSubscriberAsync();
        await using (var seed = fixture.CreateContext())
        {
            seed.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = follower.Id, PageNodeId = pageId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).IsFollowingPageAsync(follower.UserSub, pageId));
        Assert.False(await Sut(ctx).IsFollowingPageAsync(other.UserSub, pageId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IsFollowingPage_IsFalseForAnEmptyUserSub(string userSub)
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).IsFollowingPageAsync(userSub, pageId));
    }

    [Fact]
    public async Task IsFollowingPage_IsFalseForAnEmptyPageId()
    {
        var person = await SeedSubscriberAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).IsFollowingPageAsync(person.UserSub, Guid.Empty));
    }

    [Fact]
    public async Task IsOnList_IsTrueOnlyForThePersonWhoJoined()
    {
        var listId = await SeedListIdAsync();
        var member = await SeedSubscriberAsync();
        var other = await SeedSubscriberAsync();
        await using (var seed = fixture.CreateContext())
        {
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = member.Id, MailingListId = listId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).IsOnListAsync(member.UserSub, listId));
        Assert.False(await Sut(ctx).IsOnListAsync(other.UserSub, listId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IsOnList_IsFalseForAnEmptyUserSub(string userSub)
    {
        var listId = await SeedListIdAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).IsOnListAsync(userSub, listId));
    }

    [Fact]
    public async Task IsOnList_IsFalseForAnEmptyListId()
    {
        var person = await SeedSubscriberAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).IsOnListAsync(person.UserSub, Guid.Empty));
    }
}
