using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The email a signed-in person gets when they start following a page. It goes only with a new
/// follow, never to a suppressed address, and a failure to send never undoes the follow.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PageFollowWelcomeTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly string _userSub = $"dsi-{Guid.NewGuid():N}";
    private readonly string _email = $"welcome-{Guid.NewGuid():N}@school.test";
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly IPageNodeService _pages = Substitute.For<IPageNodeService>();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"welcome-test-{slug}", Title = "KS4 guidance",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _pages.GetNodeByIdAsync(_pageId).Returns(new PageNodeDto
        {
            Id = _pageId, Segment = slug, Path = $"welcome-test-{slug}", Title = "KS4 guidance", PageType = "content"
        });
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => s.EmailNormalised == _email).Select(s => s.Id).ToListAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId) || s.PageNodeId == _pageId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private SubscriberIdentity Identity() => new() { UserSub = _userSub, Email = _email };

    private async Task<bool> FollowAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriptionService(ctx).FollowPageAsync(Identity(), _pageId);
    }

    private async Task SendWelcomeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await new PageFollowWelcomeService(
                ctx, new SubscriberTokenService(ctx), _mailer, _pages, NullLogger<PageFollowWelcomeService>.Instance)
            .SendAsync(_userSub, _pageId);
    }

    [Fact]
    public async Task FollowPage_ReportsWhetherAFollowWasCreated()
    {
        Assert.True(await FollowAsync());
        Assert.False(await FollowAsync());
    }

    [Fact]
    public async Task Welcome_ForAFollower_SendsOneEmailWithThePageAndAnUnsubscribeLink()
    {
        await FollowAsync();

        await SendWelcomeAsync();

        await _mailer.Received(1).SendPageFollowWelcomeAsync(
            _email, "KS4 guidance", Arg.Is<string>(p => p.StartsWith("welcome-test-")),
            Arg.Is<string>(u => u.StartsWith("/notifications/unsubscribe/") && u.Length > 40),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Welcome_ForASuppressedAddress_SendsNothing()
    {
        await FollowAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.UserSub == _userSub)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow)
                    .SetProperty(s => s.SuppressionReason, "HardBounce"));
        }

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }

    [Fact]
    public async Task Welcome_WhenTheMailerThrows_DoesNotThrow_AndTheFollowIsKept()
    {
        await FollowAsync();
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new InvalidOperationException("Notify is down"));

        await SendWelcomeAsync();

        await using var ctx = fixture.CreateContext();
        Assert.True(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && s.Subscriber.UserSub == _userSub));
    }

    [Fact]
    public async Task Welcome_ForAPageThatHasGone_SendsNothing()
    {
        await FollowAsync();
        _pages.GetNodeByIdAsync(_pageId).Returns((PageNodeDto?)null);

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }
}
