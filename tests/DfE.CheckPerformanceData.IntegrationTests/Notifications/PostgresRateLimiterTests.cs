using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;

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

        await sut.AcquireAsync(key, limit: 5, TimeSpan.FromMilliseconds(1));
        await Task.Delay(50);
        // WSL's clock can step backwards by a couple of seconds mid-test, so only the count is
        // asserted here — not that the new WindowStartUtc is strictly later than the first.
        var decision = await sut.AcquireAsync(key, limit: 5, TimeSpan.FromMilliseconds(1));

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
