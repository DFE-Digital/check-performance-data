using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The grouped follower count the admin page grid uses: one figure per page, from one query.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionReaderFollowerCountTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedPageAsync()
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"fc-{slug}", Title = $"Follower count {slug}",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task SeedFollowerAsync(Guid pageId, bool suppressed = false)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"fc-{id:N}@example.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task CountPageFollowersByPage_ReturnsACountPerPage_AndZeroForPagesWithNone()
    {
        var two = await SeedPageAsync();
        var one = await SeedPageAsync();
        var none = await SeedPageAsync();
        await SeedFollowerAsync(two);
        await SeedFollowerAsync(two);
        await SeedFollowerAsync(one);

        await using var ctx = fixture.CreateContext();
        var counts = await new SubscriptionReader(ctx).CountPageFollowersAsync([two, one, none]);

        Assert.Equal(2, counts[two]);
        Assert.Equal(1, counts[one]);
        Assert.Equal(0, counts[none]);
        Assert.Equal(3, counts.Count);
    }

    [Fact]
    public async Task CountPageFollowersByPage_CountsSuppressedFollowersToo()
    {
        var page = await SeedPageAsync();
        await SeedFollowerAsync(page);
        await SeedFollowerAsync(page, suppressed: true);

        await using var ctx = fixture.CreateContext();
        var counts = await new SubscriptionReader(ctx).CountPageFollowersAsync([page]);

        Assert.Equal(2, counts[page]);
        Assert.Equal(await new SubscriptionReader(ctx).CountPageFollowersAsync(page), counts[page]);
    }

    [Fact]
    public async Task CountPageFollowersByPage_EmptyIdList_RunsNoQuery()
    {
        var counter = new CountingCommandInterceptor();
        await using var ctx = fixture.CreateRetryingContext(counter);

        var counts = await new SubscriptionReader(ctx).CountPageFollowersAsync(Array.Empty<Guid>());

        Assert.Empty(counts);
        Assert.Empty(counter.Commands);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(30)]
    public async Task TreeLoad_AddsOneQueryForFollowerCounts_WhateverTheRowCount(int rows)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < rows; i++) ids.Add(await SeedPageAsync());
        await SeedFollowerAsync(ids[0]);

        var counter = new CountingCommandInterceptor();
        await using var ctx = fixture.CreateRetryingContext(counter);
        var counts = await new SubscriptionReader(ctx).CountPageFollowersAsync(ids);

        Assert.Equal(rows, counts.Count);
        Assert.Equal(1, counter.CountContaining("page_subscriptions"));
        Assert.Single(counter.Commands);
    }
}
