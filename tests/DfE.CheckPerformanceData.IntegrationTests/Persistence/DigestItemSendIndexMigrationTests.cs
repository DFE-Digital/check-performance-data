using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The digest items table is read and deleted by notification send id: deleting a send, and the
// foreign key check on it, need a full index on the column. The existing one is partial (only
// ungathered items), so those statements scanned the whole table. Reads pg_indexes after the
// migration and after a roll-back, so the database itself, not the model, is what is checked.
public sealed class DigestItemSendIndexMigrationTests : IAsyncLifetime
{
    private const string MigrationSuffix = "_AddDigestItemSendIndex";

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

    private const string IndexName = "ix_notification_digest_items_notification_send_id";

    [Fact]
    public async Task AfterMigrating_TheDigestItemsHaveAFullIndexOnTheSend()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var def = await IndexDefAsync(IndexName);
        Assert.NotNull(def);
        Assert.Contains("(notification_send_id)", def);
        Assert.DoesNotContain("WHERE", def);
    }

    [Fact]
    public async Task RollingBack_DropsTheIndex()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        await ctx.Database.GetService<IMigrator>().MigrateAsync(all[all.IndexOf(target) - 1]);

        Assert.Null(await IndexDefAsync(IndexName));
    }
}
