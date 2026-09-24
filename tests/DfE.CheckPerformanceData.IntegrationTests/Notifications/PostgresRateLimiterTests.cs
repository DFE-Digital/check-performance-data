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
    private PostgresRateLimiter Sut() => new(fixture.CreateContext());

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

        // Age the row directly instead of waiting on wall-clock progression: WSL can step the clock
        // backwards by a couple of seconds mid-test (measured), which a Task.Delay-based version
        // cannot tell apart from the window genuinely not having lapsed yet — asserting only the
        // count, as the previous version of this test did, does not avoid that, because the row
        // would still show count 2 rather than a fresh window's count 1.
        var hashedKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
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
            .Select(_ => new PostgresRateLimiter(fixture.CreateContext()).AcquireAsync(key, limit: 4, window)));

        Assert.Equal(Enumerable.Range(1, 10), results.Select(r => r.Count).OrderBy(c => c));
        Assert.Equal(4, results.Count(r => r.Allowed));
    }
}
