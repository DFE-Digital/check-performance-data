using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting rate-limit rows whose window has ended. The dangerous mistake is deleting a row whose
/// window is still open, because that resets somebody's count part-way through the window.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class RateLimitPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Cutoff = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _prefix = $"purge-test-{Guid.NewGuid():N}:";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationRateLimits.Where(r => r.Key.StartsWith(_prefix)).ExecuteDeleteAsync();
    }

    private async Task SeedAsync(string name, DateTime windowStartUtc)
    {
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRateLimits.Add(new NotificationRateLimit
        {
            Key = _prefix + name, WindowStartUtc = windowStartUtc, Count = 3
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<List<string>> RemainingAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationRateLimits
            .Where(r => r.Key.StartsWith(_prefix)).Select(r => r.Key.Substring(_prefix.Length))
            .OrderBy(k => k).ToListAsync();
    }

    private async Task<int> PurgeAsync(int batchSize = 1000, CancellationToken cancellationToken = default)
    {
        await using var ctx = fixture.CreateContext();
        return await new RateLimitPurgeService(ctx, batchSize).PurgeEndedWindowsAsync(Cutoff, cancellationToken);
    }

    [Fact]
    public async Task Purge_DeletesRowsWhoseWindowStartedBeforeTheCutoff_AndKeepsTheRest()
    {
        await SeedAsync("old", Cutoff.AddHours(-5));
        await SeedAsync("just-before", Cutoff.AddSeconds(-1));
        await SeedAsync("at-cutoff", Cutoff);
        await SeedAsync("recent", Cutoff.AddHours(5));

        var deleted = await PurgeAsync();

        Assert.True(deleted >= 2);
        Assert.Equal(["at-cutoff", "recent"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WithNothingToDelete_ReturnsZeroAndChangesNothing()
    {
        await SeedAsync("recent", Cutoff.AddHours(1));

        await PurgeAsync();

        Assert.Equal(["recent"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WithMoreRowsThanOneBatch_DeletesThemAll()
    {
        for (var i = 0; i < 7; i++) await SeedAsync($"old-{i}", Cutoff.AddDays(-1));
        await SeedAsync("recent", Cutoff.AddDays(1));

        await PurgeAsync(batchSize: 3);

        Assert.Equal(["recent"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WhenAlreadyCancelled_ThrowsAndDeletesNothing()
    {
        await SeedAsync("old", Cutoff.AddDays(-1));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PurgeAsync(cancellationToken: cts.Token));

        Assert.Equal(["old"], await RemainingAsync());
    }

    // A new request for the key starts a new window while the purge runs. The purge chose the row
    // while its window had ended, waits for the request's lock, and must then see the new window.
    [Fact]
    public async Task Purge_DoesNotDeleteARowWhoseWindowARequestRenewedWhileThePurgeRan()
    {
        await SeedAsync("renewed", Cutoff.AddHours(-5));

        await using var renew = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await renew.OpenAsync();
        await using var renewTx = await renew.BeginTransactionAsync();
        await using (var command = new Npgsql.NpgsqlCommand(
            "UPDATE notification_rate_limits SET window_start_utc = @now, count = 1 WHERE key = @key",
            renew, renewTx))
        {
            command.Parameters.AddWithValue("now", Cutoff.AddHours(1));
            command.Parameters.AddWithValue("key", _prefix + "renewed");
            await command.ExecuteNonQueryAsync();
        }

        var purge = PurgeAsync();
        await WaitUntilBlockedOnAsync("notification_rate_limits");
        await renewTx.CommitAsync();
        await purge;

        Assert.Equal(["renewed"], await RemainingAsync());
    }

    // Polls pg_stat_activity until a backend waits for a row lock on the table, rather than
    // trusting a fixed delay. Bounded, so a statement that never waits fails the test.
    private async Task WaitUntilBlockedOnAsync(string table)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var poll = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await poll.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE @table", poll);
            command.Parameters.AddWithValue("table", $"%DELETE FROM {table}%");
            if ((long)(await command.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"The purge never waited for a lock on {table}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Purge_WithABatchSizeBelowOne_Throws(int batchSize)
    {
        await using var ctx = fixture.CreateContext();

        Assert.Throws<ArgumentOutOfRangeException>(() => new RateLimitPurgeService(ctx, batchSize));
    }
}
