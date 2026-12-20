using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The four admin-edited notification tables use the PostgreSQL system column xmin as their row
// version. The migration's AddColumn and DropColumn calls for xmin exist only so the model snapshot
// knows the property. The Npgsql provider writes no SQL for a column named xmin, because every
// table has that system column already. These tests run the migration on a real database and
// read the catalog, so the database itself, not the model, is what is checked.
public sealed class NotificationRowVersionMigrationTests : IAsyncLifetime
{
    private const string MigrationSuffix = "_TrackTheVersionOfAdminEditedNotificationRows";

    private static readonly string[] Tables =
        ["page_follower_lists", "notification_rules", "mailing_lists", "email_templates"];

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private PortalDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options, new FakeCurrentUserService());

    private async Task<List<string>> UserColumnsNamedXminAsync()
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT table_name FROM information_schema.columns
            WHERE table_schema = 'public' AND column_name = 'xmin'
            """;
        var tables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        return tables;
    }

    // The system column is still there after the roll-back, as on every table.
    private bool HasSystemXmin(string table)
    {
        using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM pg_attribute WHERE attrelid = to_regclass(@t) AND attname = 'xmin'";
        cmd.Parameters.AddWithValue("t", "public." + table);
        return (long)cmd.ExecuteScalar()! == 1;
    }

    private static (string Previous, string Target) Around(PortalDbContext ctx)
    {
        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        return (all[all.IndexOf(target) - 1], target);
    }

    [Fact]
    public async Task TheMigrationWritesNoSqlForXmin()
    {
        await using var ctx = CreateContext();
        var (previous, target) = Around(ctx);

        var script = ctx.GetService<IMigrator>().GenerateScript(previous, target);

        Assert.DoesNotContain("xmin", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AfterMigrating_NoTableHasAUserColumnNamedXmin()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        Assert.Empty(await UserColumnsNamedXminAsync());
    }

    [Fact]
    public async Task RollingBack_SucceedsAndLeavesNoUserColumnNamedXmin()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();
        var (previous, target) = Around(ctx);

        await ctx.Database.GetService<IMigrator>().MigrateAsync(previous);

        Assert.DoesNotContain(target, await ctx.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await UserColumnsNamedXminAsync());
        Assert.All(Tables, table => Assert.True(HasSystemXmin(table)));
    }

    // Two admins load one list. The first save changes xmin, so the second save, which still holds
    // the old value, is refused and changes nothing.
    [Fact]
    public async Task AfterMigrating_ASecondSaveFromAnOlderReadIsRefused()
    {
        await using (var setup = CreateContext())
        {
            await setup.Database.MigrateAsync();
        }

        var id = Guid.NewGuid();
        await using (var seed = CreateContext())
        {
            seed.MailingLists.Add(new MailingList
            {
                Id = id, Key = $"rv-{id:N}"[..20], Name = "Row version list", CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var first = CreateContext();
        await using var second = CreateContext();
        var firstList = await first.MailingLists.SingleAsync(l => l.Id == id);
        var secondList = await second.MailingLists.SingleAsync(l => l.Id == id);

        firstList.Name = "First admin's name";
        await first.SaveChangesAsync();

        secondList.Name = "Second admin's name";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var verify = CreateContext();
        Assert.Equal("First admin's name", (await verify.MailingLists.SingleAsync(l => l.Id == id)).Name);
    }
}
