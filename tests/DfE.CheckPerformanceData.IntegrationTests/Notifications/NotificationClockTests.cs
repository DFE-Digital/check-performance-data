using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Link lifetimes, the send-time gate and the sign-up grace period all read the injected clock.
/// Each test sets the clock years after the real time, so a service that reads the system clock
/// gives a different answer.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationClockTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2031, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _listId = Guid.NewGuid();
    private readonly string _address = $"clock-{Guid.NewGuid():N}@example.test";
    private string _listKey = string.Empty;

    public async Task InitializeAsync()
    {
        _listKey = $"clock-{_listId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = _address, Origin = "Anonymous", CreatedAtUtc = DateTime.UtcNow
        });
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "Clock list", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.ListSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task<string> MintAsync(SubscriberTokenScope scope, TimeProvider clock)
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: clock).MintAsync(_subscriberId, scope);
    }

    private async Task<SubscriberToken> RowAsync(string token)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.AsNoTracking().SingleAsync(t => t.TokenHash == hash);
    }

    // ── SubscriberTokenService ──────────────────────────────────────────────

    [Fact]
    public async Task Mint_StampsCreationAndExpiryFromTheClock()
    {
        var token = await MintAsync(SubscriberTokenScope.UnsubscribeAll, new TestClock(Start));

        var row = await RowAsync(token);
        Assert.Equal(Start.UtcDateTime, row.CreatedAtUtc);
        Assert.Equal(Start.UtcDateTime.AddMonths(SubscriberTokenService.DefaultLifetimeMonths), row.ExpiresAtUtc);
    }

    [Fact]
    public async Task Describe_UsesTheClockForExpiry()
    {
        var clock = new TestClock(Start);
        var token = await MintAsync(SubscriberTokenScope.UnsubscribeAll, clock);

        await using var ctx = fixture.CreateContext();
        var sut = new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: clock);
        clock.Now = Start.AddMonths(SubscriberTokenService.DefaultLifetimeMonths).AddDays(-1);
        Assert.NotNull(await sut.DescribeAsync(token));
        clock.Now = Start.AddMonths(SubscriberTokenService.DefaultLifetimeMonths).AddDays(1);
        Assert.Null(await sut.DescribeAsync(token));
    }

    [Fact]
    public async Task Revoke_StampsTheRevocationFromTheClock()
    {
        var clock = new TestClock(Start);
        var token = await MintAsync(SubscriberTokenScope.UnsubscribeAll, clock);

        await using (var ctx = fixture.CreateContext())
        {
            clock.Now = Start.AddHours(3);
            await new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: clock).RevokeAsync(token);
        }

        Assert.Equal(Start.AddHours(3).UtcDateTime, (await RowAsync(token)).RevokedAtUtc);
    }

    // ── TokenPreferencesService ─────────────────────────────────────────────

    [Fact]
    public async Task PreferencesLink_ExpiresByTheClock()
    {
        var clock = new TestClock(Start);
        var token = await MintAsync(SubscriberTokenScope.ManagePreferences, clock);

        await using var ctx = fixture.CreateContext();
        var sut = new TokenPreferencesService(ctx, clock);
        clock.Now = Start.AddDays(1);
        Assert.NotNull(await sut.GetAsync(token));
        clock.Now = Start.AddMonths(SubscriberTokenService.DefaultLifetimeMonths).AddDays(1);
        Assert.Null(await sut.GetAsync(token));
    }

    // ── SignupConfirmationGate ──────────────────────────────────────────────

    private async Task<string> AddConfirmTokenAsync(DateTime expiresAt)
    {
        var hash = SubscriberTokenService.HashForLookup(Guid.NewGuid().ToString("N"))!;
        await using var ctx = fixture.CreateContext();
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, TokenHash = hash, EmailNormalised = _address,
            Scope = nameof(SubscriberTokenScope.ConfirmAddress),
            CreatedAtUtc = Start.UtcDateTime, ExpiresAtUtc = expiresAt
        });
        await ctx.SaveChangesAsync();
        return hash;
    }

    private SignupConfirmationEmail EmailFor(string hash) => new()
    {
        Kind = SignupConfirmationKind.List, Email = _address, Title = "News",
        ConfirmUrl = "/notifications/confirm/x", Target = "list news", TokenHash = hash
    };

    [Fact]
    public async Task Gate_JudgesLiveLinksByTheClock()
    {
        var hash = await AddConfirmTokenAsync(Start.UtcDateTime.AddHours(1));
        var clock = new TestClock(Start);

        await using var ctx = fixture.CreateContext();
        var gate = new SignupConfirmationGate(ctx, clock);
        Assert.True(await gate.IsStillWantedAsync(EmailFor(hash), CancellationToken.None));
        clock.Now = Start.AddHours(2);
        Assert.False(await gate.IsStillWantedAsync(EmailFor(hash), CancellationToken.None));
    }

    [Fact]
    public async Task Gate_RecordsSendTimesFromTheClock()
    {
        var sent = await AddConfirmTokenAsync(Start.UtcDateTime.AddHours(1));
        var failed = await AddConfirmTokenAsync(Start.UtcDateTime.AddHours(1));

        await using (var ctx = fixture.CreateContext())
        {
            var gate = new SignupConfirmationGate(ctx, new TestClock(Start.AddMinutes(5)));
            await gate.RecordSentAsync(EmailFor(sent), CancellationToken.None);
            await gate.RecordNotSentAsync(EmailFor(failed), CancellationToken.None);
        }

        await using var read = fixture.CreateContext();
        Assert.Equal(Start.AddMinutes(5).UtcDateTime,
            (await read.SubscriberTokens.AsNoTracking().SingleAsync(t => t.TokenHash == sent)).EmailedAtUtc);
        Assert.Equal(Start.AddMinutes(5).UtcDateTime,
            (await read.SubscriberTokens.AsNoTracking().SingleAsync(t => t.TokenHash == failed)).EmailFailedAtUtc);
    }

    // ── ConfirmAddressToken ─────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmAddressToken_ExpiresFromTheGivenTime_AndRevokesAtTheGivenTime()
    {
        string token;
        await using (var ctx = fixture.CreateContext())
        {
            token = await ConfirmAddressToken.MintAsync(
                ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: new TestClock(Start)), Start.UtcDateTime,
                TimeSpan.FromDays(7), _subscriberId, _listId, null, SubscriberNames.None, CancellationToken.None);
        }

        Assert.Equal(Start.UtcDateTime.AddDays(7), (await RowAsync(token)).ExpiresAtUtc);

        await using (var ctx = fixture.CreateContext())
        {
            await ConfirmAddressToken.RevokeUnsentAsync(
                ctx, SubscriberTokenService.HashForLookup(token)!, Start.UtcDateTime.AddMinutes(4),
                CancellationToken.None);
        }

        Assert.Equal(Start.UtcDateTime.AddMinutes(4), (await RowAsync(token)).RevokedAtUtc);
    }

    // ── OpenSignupService ───────────────────────────────────────────────────

    private OpenSignupService SignupService(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, ImmediateSignupConfirmationQueue queue,
        TimeProvider clock) =>
        new(ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService(), clock: clock), queue, TestRateLimiter.For(ctx),
            new FakeSourceCheck(), Options.Create(new NotificationAbuseSettings()),
            NullLogger<OpenSignupService>.Instance, NoRules.Service(), clock: clock);

    private static INotificationMailer Mailer()
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
        return mailer;
    }

    [Fact]
    public async Task Request_KeepsAnUnsentLinkOnlyForTheGraceTakenFromTheClock()
    {
        var address = $"clock-open-{Guid.NewGuid():N}@example.test";
        var clock = new TestClock(Start);
        var queue = new ImmediateSignupConfirmationQueue(Mailer());
        var client = $"client-{Guid.NewGuid():N}";
        try
        {
            await using var ctx = fixture.CreateContext();
            var sut = SignupService(ctx, queue, clock);
            await sut.RequestAsync(address, _listKey, client);

            // Inside the grace the first link may still be queued, so no second link goes out.
            clock.Now = Start.Add(OpenSignupService.UnsentLinkGrace).AddMinutes(-1);
            await sut.RequestAsync(address, _listKey, client);
            Assert.Single(queue.Queued);

            // Past the grace an unsent link no longer counts, so a fresh one goes out.
            clock.Now = Start.Add(OpenSignupService.UnsentLinkGrace).AddMinutes(1);
            await sut.RequestAsync(address, _listKey, client);
            Assert.Equal(2, queue.Queued.Count);
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            var ids = await cleanup.Subscribers.Where(s => s.EmailNormalised == address).Select(s => s.Id).ToListAsync();
            await cleanup.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
            await cleanup.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
            await cleanup.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Confirm_JudgesTheLinkLifetimeByTheClock()
    {
        var address = $"clock-conf-{Guid.NewGuid():N}@example.test";
        var clock = new TestClock(Start);
        var queue = new ImmediateSignupConfirmationQueue(Mailer());
        try
        {
            await using var ctx = fixture.CreateContext();
            var sut = SignupService(ctx, queue, clock);
            await sut.RequestAsync(address, _listKey, $"client-{Guid.NewGuid():N}");
            var token = Assert.Single(queue.Queued).ConfirmUrl.Split('/').Last();

            clock.Now = Start.AddYears(1);
            var late = await sut.ConfirmAsync(token, null, null);
            Assert.Equal(ConfirmSignupResult.LinkInvalid, late.Result);

            clock.Now = Start.AddHours(1);
            var inTime = await sut.ConfirmAsync(token, null, null);
            Assert.Equal(ConfirmSignupResult.Confirmed, inTime.Result);
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            var ids = await cleanup.Subscribers.Where(s => s.EmailNormalised == address).Select(s => s.Id).ToListAsync();
            await cleanup.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
            await cleanup.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
            await cleanup.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        }
    }
}
