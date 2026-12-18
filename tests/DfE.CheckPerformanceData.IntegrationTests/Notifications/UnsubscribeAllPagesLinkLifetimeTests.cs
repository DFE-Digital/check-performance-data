using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The unsubscribe link of a digest stops every page follow of the address. An expired or revoked
/// link must stop nothing, and must look the same as any other dead link.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class UnsubscribeAllPagesLinkLifetimeTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _pageId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var slug = _pageId.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = $"{_subscriberId:N}@school.test", Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"all-pages-{slug}", Title = "Followed page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.SubscriptionEvents.Where(e => e.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private async Task<string> MintAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAllPages);
    }

    private async Task KillAsync(string token, bool expire)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        await using var ctx = fixture.CreateContext();
        var rows = ctx.SubscriberTokens.Where(t => t.TokenHash == hash);
        if (expire)
        {
            await rows.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1)));
        }
        else
        {
            await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RevokeAsync(token);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeadLink_IsNotDescribed_AndStopsNothing(bool expired)
    {
        var token = await MintAsync();
        await KillAsync(token, expired);

        await using var ctx = fixture.CreateContext();
        var sut = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        Assert.Null(await sut.DescribeAsync(token));
        Assert.False(await sut.RedeemAsync(token));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == _pageId));
        var row = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == _subscriberId);
        Assert.Null(row.UsedAtUtc);
    }

    [Fact]
    public async Task ALiveLink_StopsTheFollow()
    {
        var token = await MintAsync();

        await using var ctx = fixture.CreateContext();
        Assert.True(await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RedeemAsync(token));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
    }
}
