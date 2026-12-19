using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The settle runs at the top of each drain pass. Without these partial indexes two of its
// statements read a whole table: the check for drained sends read every recipient row, and both
// that check and the stopped-send sweep read every send. Reads pg_indexes after the migration and
// after a roll-back, so the database itself, not the model, is what is checked.
public sealed class NotificationSettleIndexesMigrationTests : IAsyncLifetime
{
    private const string MigrationSuffix = "_AddNotificationSettleIndexes";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private PortalDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options, new FakeCurrentUserService());

    private async Task<string?> IndexDefAsync(string name)
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname = @name";
        cmd.Parameters.AddWithValue("name", name);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    [Fact]
    public async Task AfterMigrating_TheSettleStatementsHaveTheirPartialIndexes()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var inFlight = await IndexDefAsync("ix_notification_send_recipients_in_flight");
        Assert.NotNull(inFlight);
        Assert.Contains("(notification_send_id)", inFlight);
        Assert.Contains("'Pending'", inFlight);
        Assert.Contains("'Sending'", inFlight);

        var incomplete = await IndexDefAsync("ix_notification_sends_incomplete");
        Assert.NotNull(incomplete);
        Assert.Contains("(id)", incomplete);
        Assert.Contains("WHERE (completed_at_utc IS NULL)", incomplete);

        var stopped = await IndexDefAsync("ix_notification_sends_stopped");
        Assert.NotNull(stopped);
        Assert.Contains("(id)", stopped);
        Assert.Contains("WHERE (cancelled_at_utc IS NOT NULL)", stopped);
    }

    [Fact]
    public async Task RollingBack_DropsTheSettleIndexes()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        await ctx.Database.GetService<IMigrator>().MigrateAsync(all[all.IndexOf(target) - 1]);

        Assert.Null(await IndexDefAsync("ix_notification_send_recipients_in_flight"));
        Assert.Null(await IndexDefAsync("ix_notification_sends_incomplete"));
        Assert.Null(await IndexDefAsync("ix_notification_sends_stopped"));
    }
}
