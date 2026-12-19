using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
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
    private readonly INotifyRuntime _notify = Substitute.For<INotifyRuntime>();
    private readonly INotificationOutbox _outbox = Substitute.For<INotificationOutbox>();

    public async Task InitializeAsync()
    {
        _notify.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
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
            .Returns(DirectSendResult.Sent);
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
        return await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).FollowPageAsync(Identity(), _pageId);
    }

    private async Task SendWelcomeAsync(INotificationMailer? mailer = null)
    {
        await using var ctx = fixture.CreateContext();
        await new PageFollowWelcomeService(
                ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), mailer ?? _mailer, _pages, _notify, _outbox, NullLogger<PageFollowWelcomeService>.Instance)
            .SendAsync(_userSub, _pageId);
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task SendWelcomeAtAsync(TimeProvider clock)
    {
        await using var ctx = fixture.CreateContext();
        await new PageFollowWelcomeService(
                ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: clock), _mailer, _pages, _notify, _outbox,
                NullLogger<PageFollowWelcomeService>.Instance, clock)
            .SendAsync(_userSub, _pageId);
    }

    // The 24-hour cooldown counts from the injected clock, so a welcome 25 hours later goes out and
    // one an hour later does not. The clock sits years after the real time, so a system-clock cooldown
    // would hold the second welcome back.
    [Fact]
    public async Task Cooldown_AndSentTime_FollowTheInjectedClock()
    {
        var start = new DateTimeOffset(2031, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new TestClock(start);
        await FollowAsync();

        await SendWelcomeAtAsync(clock);
        clock.Now = start.AddHours(1);
        await SendWelcomeAtAsync(clock);
        await _mailer.Received(1).SendPageFollowWelcomeAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        clock.Now = start.AddHours(25);
        await SendWelcomeAtAsync(clock);
        await _mailer.Received(2).SendPageFollowWelcomeAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        await using var ctx = fixture.CreateContext();
        var emailed = await ctx.SubscriberTokens.AsNoTracking()
            .Where(t => t.Subscriber.EmailNormalised == _email).Select(t => t.EmailedAtUtc).ToListAsync();
        Assert.Contains(start.UtcDateTime, emailed);
        Assert.Contains(start.AddHours(25).UtcDateTime, emailed);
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

    private async Task UnfollowAsync()
    {
        await using var ctx = fixture.CreateContext();
        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnfollowPageAsync(_userSub, _pageId);
    }

    private async Task<List<SubscriberToken>> WelcomeTokensAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens
            .Where(t => t.Subscriber.UserSub == _userSub && t.PageNodeId == _pageId)
            .ToListAsync();
    }

    [Fact]
    public async Task Welcome_FollowUnfollowFollowWithin24Hours_SendsOne()
    {
        await FollowAsync();
        await SendWelcomeAsync();
        await UnfollowAsync();
        await FollowAsync();

        await SendWelcomeAsync();

        await _mailer.ReceivedWithAnyArgs(1).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
        Assert.Single(await WelcomeTokensAsync());
    }

    [Fact]
    public async Task Welcome_AfterTheCooldown_SendsAgain()
    {
        await FollowAsync();
        await SendWelcomeAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.SubscriberTokens.Where(t => t.Subscriber.UserSub == _userSub)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailedAtUtc, DateTime.UtcNow.AddHours(-25)));
        }

        await SendWelcomeAsync();

        await _mailer.ReceivedWithAnyArgs(2).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }

    // An email that certainly did not go, and a mocked one that only went to the log, leave no live
    // link and start no wait. Once sending is live, the next follow gets a real welcome.
    [Theory]
    [InlineData(DirectSendResult.NotSent)]
    [InlineData(DirectSendResult.Mocked)]
    public async Task Welcome_ThatNobodyGot_RevokesItsToken_AndDoesNotStartACooldown(DirectSendResult first)
    {
        await FollowAsync();
        MailerReturns(first);

        await SendWelcomeAsync();

        var tokens = await WelcomeTokensAsync();
        Assert.Single(tokens);
        Assert.NotNull(tokens[0].RevokedAtUtc);
        Assert.Null(tokens[0].EmailedAtUtc);

        MailerReturns(DirectSendResult.Sent);
        await SendWelcomeAsync();

        await _mailer.ReceivedWithAnyArgs(2).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }

    // A timeout after Notify accepted the email: the person may have it, so its unsubscribe link
    // keeps working, and a second welcome within the wait would be a duplicate.
    [Fact]
    public async Task Welcome_ThatMayHaveGone_KeepsItsLinkLive_AndStartsTheCooldown()
    {
        await FollowAsync();
        MailerReturns(DirectSendResult.MayHaveGone);

        await SendWelcomeAsync();

        var tokens = await WelcomeTokensAsync();
        Assert.Single(tokens);
        Assert.Null(tokens[0].RevokedAtUtc);

        MailerReturns(DirectSendResult.Sent);
        await SendWelcomeAsync();

        await _mailer.ReceivedWithAnyArgs(1).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }

    // A follow, unfollow and follow that land together run two welcomes at once. Both pass a
    // cooldown that is only read, so the wait is reserved before the send.
    [Fact]
    public async Task Welcome_TwoAtOnce_SendsOne()
    {
        await FollowAsync();
        var release = new TaskCompletionSource();
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await release.Task;
                return DirectSendResult.Sent;
            });

        var first = SendWelcomeAsync();
        var second = SendWelcomeAsync();
        await Task.Delay(TimeSpan.FromSeconds(1));
        release.SetResult();
        await Task.WhenAll(first, second);

        await _mailer.ReceivedWithAnyArgs(1).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
        Assert.Single(await WelcomeTokensAsync());
    }

    private void MailerReturns(DirectSendResult result) =>
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(result);

    [Fact]
    public async Task Welcome_WhenSendingIsOff_SendsNoEmailMintsNoTokenAndLogsNotSent()
    {
        await FollowAsync();
        _notify.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
        await _mailer.Received(1).LogPageFollowWelcomeNotSentAsync(
            _email, "KS4 guidance", Arg.Any<string>(), NotifyMockReason.SendingOff, Arg.Any<CancellationToken>());
        Assert.Empty(await WelcomeTokensAsync());
    }

    // A pause follows a Notify key that was rejected or a Notify outage. A welcome is optional, so
    // while the outbox is paused it is skipped: no email, no link, and no wait is reserved.
    [Fact]
    public async Task Welcome_WhenTheOutboxIsPaused_SendsNothingAndReservesNothing()
    {
        await FollowAsync();
        _outbox.IsPausedAsync(Arg.Any<CancellationToken>()).Returns(true);

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
        Assert.Empty(await WelcomeTokensAsync());
    }

    [Fact]
    public async Task Welcome_WhenThePauseHasEnded_SendsTheEmail()
    {
        await FollowAsync();
        _outbox.IsPausedAsync(Arg.Any<CancellationToken>()).Returns(true, false);

        await SendWelcomeAsync();
        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);

        await SendWelcomeAsync();
        await _mailer.Received(1).SendPageFollowWelcomeAsync(
            _email, "KS4 guidance", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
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

    // Suppression comes before the sending switch, as in the sign-up confirmation gate: an address
    // that must get no mail gets no "not sent" log row either.
    [Fact]
    public async Task Welcome_ForASuppressedAddress_WhenSendingIsOff_WritesNoLogRow()
    {
        await FollowAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.UserSub == _userSub)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow)
                    .SetProperty(s => s.SuppressionReason, "HardBounce"));
        }
        _notify.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().LogPageFollowWelcomeNotSentAsync(
            default!, default!, default!, default, default);
        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
    }

    [Fact]
    public async Task Welcome_WhenTheMailerThrows_DoesNotThrow_AndTheFollowIsKept()
    {
        await FollowAsync();
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<DirectSendResult>>(_ => throw new InvalidOperationException("Notify is down"));

        await SendWelcomeAsync();

        await using var ctx = fixture.CreateContext();
        Assert.True(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && s.Subscriber.UserSub == _userSub));
    }

    // The real mailer, with a template store that fails. Rendering runs before the Notify call, so
    // no email holds the link: it is revoked, and the wait is given back so a later follow welcomes.
    [Fact]
    public async Task Welcome_ThatFailsBeforeTheSend_RevokesItsLink_AndGivesBackTheWait()
    {
        await FollowAsync();
        var templates = Substitute.For<IEmailTemplateService>();
        templates.RenderPublishedAsync(
                Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns<RenderedTemplate?>(_ => throw new InvalidOperationException("The template store is down"));
        var mailer = new DfE.CheckPerformanceData.Infrastructure.Notify.NotificationMailer(
            Substitute.For<INotifyRuntime>(), Microsoft.Extensions.Options.Options.Create(new NotifySettings()),
            templates, Substitute.For<IEmailLog>(),
            NullLogger<DfE.CheckPerformanceData.Infrastructure.Notify.NotificationMailer>.Instance);

        await SendWelcomeAsync(mailer);

        var token = Assert.Single(await WelcomeTokensAsync());
        Assert.NotNull(token.RevokedAtUtc);
        Assert.Null(token.EmailedAtUtc);

        await SendWelcomeAsync(mailer);
        await templates.Received(2).RenderPublishedAsync(
            Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>());
    }

    // An exception that leaves the mailer has an unknown outcome: the email may have gone. The
    // link stays live and the wait stands, so a second welcome within the wait sends nothing.
    [Fact]
    public async Task Welcome_WhenTheMailerThrows_KeepsItsLinkLive_AndTheWait()
    {
        await FollowAsync();
        _mailer.SendPageFollowWelcomeAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<DirectSendResult>>(_ => throw new InvalidOperationException("Unknown failure"));

        await SendWelcomeAsync();
        await SendWelcomeAsync();

        var token = Assert.Single(await WelcomeTokensAsync());
        Assert.Null(token.RevokedAtUtc);
        Assert.NotNull(token.EmailedAtUtc);
        await _mailer.ReceivedWithAnyArgs(1).SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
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

    // The welcome runs after the redirect, so the person may have unfollowed since. A welcome for
    // a page they no longer follow is dropped: no email, no link, no reservation, no log row.
    [Fact]
    public async Task Welcome_AfterAnUnfollow_SendsNothingMintsNoTokenAndReservesNothing()
    {
        await FollowAsync();
        await UnfollowAsync();

        await SendWelcomeAsync();

        await _mailer.DidNotReceiveWithAnyArgs().SendPageFollowWelcomeAsync(
            default!, default!, default!, default!, default);
        await _mailer.DidNotReceiveWithAnyArgs().LogPageFollowWelcomeNotSentAsync(
            default!, default!, default!, default, default);
        Assert.Empty(await WelcomeTokensAsync());
    }
}
