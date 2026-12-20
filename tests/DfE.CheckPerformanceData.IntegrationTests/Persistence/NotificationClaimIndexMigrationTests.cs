using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The outbox claim takes waiting rows and in-progress rows with a passed lease in one statement,
// oldest first, with a LIMIT. One partial index holds both kinds of row in created_at_utc order,
// so the claim reads the oldest rows and stops. It replaces the index on waiting rows only. Reads
// pg_indexes after the migration and after a roll-back, so the database itself is checked.
public sealed class NotificationClaimIndexMigrationTests : IAsyncLifetime
{
    private const string MigrationSuffix = "_ServeTheOutboxClaimInOrderFromOneIndex";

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
    public async Task AfterMigrating_TheClaimHasOneOrderedIndexOnWaitingAndInProgressRows()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var claim = await IndexDefAsync("ix_notification_send_recipients_in_flight_created_at");
        Assert.NotNull(claim);
        Assert.Contains("(created_at_utc)", claim);
        Assert.Contains("'Pending'", claim);
        Assert.Contains("'Sending'", claim);

        Assert.Null(await IndexDefAsync("ix_notification_send_recipients_pending_created_at"));
        Assert.NotNull(await IndexDefAsync("ix_notification_send_recipients_in_flight"));
    }

    [Fact]
    public async Task RollingBack_PutsBackTheIndexOnWaitingRows()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        await ctx.Database.GetService<IMigrator>().MigrateAsync(all[all.IndexOf(target) - 1]);

        Assert.Null(await IndexDefAsync("ix_notification_send_recipients_in_flight_created_at"));
        var pending = await IndexDefAsync("ix_notification_send_recipients_pending_created_at");
        Assert.NotNull(pending);
        Assert.Contains("(created_at_utc)", pending);
        Assert.Contains("WHERE ((status)::text = 'Pending'::text)", pending);
    }
}
