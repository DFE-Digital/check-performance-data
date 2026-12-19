using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The limiter needs to report enough for a refused caller to be told when they can try again:
/// the count it saw and the window it opened, not just yes or no.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PostgresRateLimiterTests(PostgresFixture fixture)
{
    private PostgresRateLimiter Sut() => TestRateLimiter.For(fixture.CreateContext());

    // A key names an address or a client IP. A plain hash of either is reversed by guessing (an
    // IPv4 address has only 2^32 values), so the stored key is an HMAC with the service's secret.
    [Fact]
    public async Task Acquire_StoresAKeyedHash_NeverAPlainHashOfTheKey()
    {
        var key = $"signup:addr:{Guid.NewGuid():N}@example.test";
        await Sut().AcquireAsync(key, limit: 5, TimeSpan.FromMinutes(30));

        var plain = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        await using var ctx = fixture.CreateContext();
        Assert.Equal(0, await ctx.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM notification_rate_limits WHERE key = {plain}")
            .SingleAsync());
        Assert.Equal(1, await ctx.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM notification_rate_limits WHERE key = {TestRateLimiter.HashOf(key)}")
            .SingleAsync());
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // The window is read from the injected clock, so a test can step past it without sleeping.
    [Fact]
    public async Task Acquire_UsesTheInjectedClock_ForTheWindowStartAndTheRoll()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var start = new DateTimeOffset(2041, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var clock = new FakeClock(start);
        var sut = TestRateLimiter.For(fixture.CreateContext(), clock);

        var first = await sut.AcquireAsync(key, limit: 1, window);
        clock.Now = start.AddMinutes(29);
        var refused = await sut.AcquireAsync(key, limit: 1, window);
        clock.Now = start.AddMinutes(31);
        var rolled = await sut.AcquireAsync(key, limit: 1, window);

        Assert.Equal(start.UtcDateTime, first.WindowStartUtc);
        Assert.False(refused.Allowed);
        Assert.True(rolled.Allowed);
        Assert.Equal(start.AddMinutes(31).UtcDateTime, rolled.WindowStartUtc);
    }

    private static string UniqueKey() => $"test:{Guid.NewGuid()}";

    [Fact]
    public async Task Acquire_FirstAttempt_IsAllowed_WithCountOne_AndResetOneWindowAfterStart()
    {
        var window = TimeSpan.FromMinutes(30);

        var decision = await Sut().AcquireAsync(UniqueKey(), limit: 5, window);

        Assert.True(decision.Allowed);
        Assert.Equal(1, decision.Count);
        Assert.Equal(window, decision.ResetsAtUtc - decision.WindowStartUtc);
        Assert.Equal(DateTimeKind.Utc, decision.WindowStartUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, decision.ResetsAtUtc.Kind);
    }

    [Fact]
    public async Task Acquire_PastTheLimit_IsRefused_AndReportsTheSameReset()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var sut = Sut();

        var first = await sut.AcquireAsync(key, limit: 2, window);
        await sut.AcquireAsync(key, limit: 2, window);
        var third = await sut.AcquireAsync(key, limit: 2, window);

        Assert.False(third.Allowed);
        Assert.Equal(3, third.Count);
        Assert.Equal(first.ResetsAtUtc, third.ResetsAtUtc);
    }

    [Fact]
    public async Task Acquire_AfterTheWindowLapses_StartsAFreshWindow()
    {
        var key = UniqueKey();
        var sut = Sut();

        await sut.AcquireAsync(key, limit: 5, TimeSpan.FromHours(1));

        // Age the row directly rather than waiting on the wall clock: WSL can step the clock
        // backwards by a couple of seconds mid-test, and a delay-based wait cannot tell that apart
        // from the window not having lapsed yet.
        var hashedKey = TestRateLimiter.HashOf(key);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE notification_rate_limits SET window_start_utc = window_start_utc - interval '1 day' WHERE key = {hashedKey}");
        }

        var decision = await sut.AcquireAsync(key, limit: 5, TimeSpan.FromHours(1));

        Assert.Equal(1, decision.Count);
    }

    [Fact]
    public async Task Acquire_WithNonPositiveLimit_AlwaysAllows()
    {
        var decision = await Sut().AcquireAsync(UniqueKey(), limit: 0, TimeSpan.FromMinutes(30));

        Assert.True(decision.Allowed);
        Assert.Equal(0, decision.Count);
    }

    [Fact]
    public async Task TryAcquire_StillReturnsAllowedFlag()
    {
        var key = UniqueKey();
        var sut = Sut();

        Assert.True(await sut.TryAcquireAsync(key, limit: 1, TimeSpan.FromMinutes(30)));
        Assert.False(await sut.TryAcquireAsync(key, limit: 1, TimeSpan.FromMinutes(30)));
    }

    [Fact]
    public async Task Acquire_TenParallelCallsOnOneKey_GiveDistinctCountsWithExactlyTheLimitAllowed()
    {
        // Each caller gets its own context (a shared one is not thread-safe), but the same hashed
        // key, so this exercises the same row-lock serialisation a real deployment relies on.
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);

        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => TestRateLimiter.For(fixture.CreateContext()).AcquireAsync(key, limit: 4, window)));

        Assert.Equal(Enumerable.Range(1, 10), results.Select(r => r.Count).OrderBy(c => c));
        Assert.Equal(4, results.Count(r => r.Allowed));
    }

    [Fact]
    public async Task Forget_RemovesTheHashedKey_SoTheNextAttemptStartsAFreshWindow()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var sut = Sut();
        await sut.AcquireAsync(key, limit: 5, window);
        await sut.AcquireAsync(key, limit: 5, window);

        var hashedKey = TestRateLimiter.HashOf(key);
        await using (var ctx = fixture.CreateContext())
        {
            Assert.Equal(1, await ctx.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM notification_rate_limits WHERE key = {hashedKey}")
                .SingleAsync());
        }

        await sut.ForgetAsync(key);

        await using (var ctx = fixture.CreateContext())
        {
            Assert.Equal(0, await ctx.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM notification_rate_limits WHERE key = {hashedKey}")
                .SingleAsync());
        }

        var next = await sut.AcquireAsync(key, limit: 5, window);
        Assert.Equal(1, next.Count);
    }

    // A caller that checks several limits in turn gives back the attempts of the limits that passed
    // when a later one refuses. The refund takes back exactly one attempt.
    [Fact]
    public async Task Refund_GivesBackOneAttempt_InTheSameWindow()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var sut = Sut();

        await sut.AcquireAsync(key, limit: 5, window);
        var second = await sut.AcquireAsync(key, limit: 5, window);
        await sut.RefundAsync(key, second);

        Assert.Equal(2, (await sut.AcquireAsync(key, limit: 5, window)).Count);
    }

    // A refund for a window that has rolled since the attempt takes nothing from the new window.
    [Fact]
    public async Task Refund_AfterTheWindowRolled_TakesNothingFromTheNewWindow()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var start = new DateTimeOffset(2041, 6, 7, 8, 9, 10, TimeSpan.Zero);
        var clock = new FakeClock(start);
        var sut = TestRateLimiter.For(fixture.CreateContext(), clock);

        var old = await sut.AcquireAsync(key, limit: 5, window);
        clock.Now = start.AddMinutes(31);
        await sut.AcquireAsync(key, limit: 5, window);
        await sut.RefundAsync(key, old);

        Assert.Equal(2, (await sut.AcquireAsync(key, limit: 5, window)).Count);
    }

    // Two refunds of one attempt, or a refund of a key that was forgotten, never make a count below zero.
    [Fact]
    public async Task Refund_NeverTakesTheCountBelowZero()
    {
        var key = UniqueKey();
        var window = TimeSpan.FromMinutes(30);
        var sut = Sut();

        var first = await sut.AcquireAsync(key, limit: 5, window);
        await sut.RefundAsync(key, first);
        await sut.RefundAsync(key, first);

        Assert.Equal(1, (await sut.AcquireAsync(key, limit: 5, window)).Count);
    }
}
