using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// A database made before the email log had a manage key has role grants but no "email-log-manage"
// grant. The GrantEmailLogManageSection migration gives it to the admin role there, once, and to
// no other role. It runs only on a database that already has grants: a new database stays empty,
// so the start-up seeder still writes the full defaults.
// Each test gets its own container, because each applies the chain only part-way.
public sealed class EmailLogManageGrantMigrationTests : IAsyncLifetime
{
    private const string BeforeGrant = "20261211111410_AddSubscriberTokenExpiry";
    private const string Manage = "email-log-manage";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private PortalDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), npgsql => npgsql.EnableRetryOnFailure())
            .Options, new FakeCurrentUserService());

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<List<string>> SectionsOfAsync(string role)
    {
        await using var ctx = CreateContext();
        return await ctx.AdminSectionAccesses.Where(a => a.RoleName == role)
            .Select(a => a.SectionKey).OrderBy(s => s).ToListAsync();
    }

    // Start-up does the same two steps: apply migrations, then run the seeder.
    private async Task StartAsync()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();
        await using (var ctx = CreateContext())
            await new DefaultAdminAccessSeeder(new AdminSectionAccessRepository(ctx)).SeedIfEmptyAsync();
    }

    // The grid as it was before the key: the admin has the read key, an editor has a CMS grant and
    // a hand-ticked read key.
    private async Task MakeAnOldDatabaseAsync()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.GetService<IMigrator>().MigrateAsync(BeforeGrant);
        await ExecuteAsync("""
            INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy") VALUES
              ('cypmd_content_access_user', 'content-pages', now(), 'system'),
              ('cypmd_content_access_user', 'email-log', now(), 'system'),
              ('cypmd_admin', 'content-pages', now(), 'system'),
              ('cypmd_admin', 'email-log', now(), 'system');
            """);
    }

    [Fact]
    public async Task AnOldDatabase_GivesTheManageKeyToTheAdminRoleOnly()
    {
        await MakeAnOldDatabaseAsync();

        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();

        Assert.Contains(Manage, await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole));
        // An editor who was hand-granted the read key can still read, but not resend or delete.
        // Later migrations add their own keys, so only the keys set up here are compared.
        Assert.Equal(["content-pages", "email-log"],
            (await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole)).Where(s => !s.StartsWith("notification-")));
    }

    [Fact]
    public async Task TheGrantIsWrittenOnce_AndStartingAgainDoesNotDuplicateIt()
    {
        await MakeAnOldDatabaseAsync();
        await StartAsync();
        await StartAsync();

        Assert.Single(await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole), Manage);
    }

    // An admin role that already holds the manage key, for example ticked by hand, gets no second copy.
    [Fact]
    public async Task AnOldDatabaseThatAlreadyHasTheGrant_GetsNoSecondCopy()
    {
        await MakeAnOldDatabaseAsync();
        await ExecuteAsync("""
            INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy") VALUES
              ('cypmd_admin', 'email-log-manage', now(), 'system');
            """);

        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();

        Assert.Single(await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole), Manage);
    }

    [Fact]
    public async Task ANewDatabase_StaysEmpty_SoTheSeederWritesTheFullDefaults()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();
        Assert.Empty(await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole));

        await StartAsync();

        Assert.Contains(Manage, await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole));
        Assert.DoesNotContain(Manage, await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole));
    }
}
