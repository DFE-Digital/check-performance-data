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

// #931: the ApplyAdminRoleMatrix migration gives a populated database the defaults of the
// "Who can see what" matrix, one time. A new database stays empty, so the start-up seeder writes
// the same defaults. Each test gets its own container, because each applies the chain part-way.
public sealed class AdminRoleMatrixMigrationTests : IAsyncLifetime
{
    private const string BeforeMatrix = "20261125195032_AddReleaseWrittenLaestabs";
    private const string Marker = "__registered__";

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
        // Sorted here, not in SQL: the database collation does not sort "_" as ordinal does.
        var sections = await ctx.AdminSectionAccesses.Where(a => a.RoleName == role)
            .Select(a => a.SectionKey).ToListAsync();
        return sections.Order(StringComparer.Ordinal).ToList();
    }

    private static List<string> Expected(string role, bool withMarker = false) =>
        DefaultAdminAccessSeeder.DefaultGrants[role]
            .Concat(withMarker ? [Marker] : [])
            .Order(StringComparer.Ordinal).ToList();

    // Start-up does the same two steps: apply migrations, then run the seeder.
    private async Task StartAsync()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();
        await using (var ctx = CreateContext())
            await new DefaultAdminAccessSeeder(new AdminSectionAccessRepository(ctx)).SeedIfEmptyAsync();
    }

    // The grid as it was before #931: the old editor defaults, an extra grant an admin ticked,
    // and the marker that Role settings writes.
    private async Task MakeAnOldDatabaseAsync()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.GetService<IMigrator>().MigrateAsync(BeforeMatrix);
        await ExecuteAsync("""
            INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy") VALUES
              ('cypmd_content_access_user', 'content-pages', now(), 'system'),
              ('cypmd_content_access_user', 'seed-sample-pages', now(), 'system'),
              ('cypmd_content_access_user', 'messages-inbox', now(), 'system'),
              ('cypmd_content_access_user', '__registered__', now(), 'system'),
              ('cypmd_admin', 'role-settings', now(), 'system');
            """);
    }

    [Fact]
    public async Task AnOldDatabase_ReplacesTheContentAdminGrants_AndKeepsItsMarker()
    {
        await MakeAnOldDatabaseAsync();

        await StartAsync();

        Assert.Equal(Expected(AdminRoles.ContentAdmin, withMarker: true), await SectionsOfAsync(AdminRoles.ContentAdmin));
    }

    [Fact]
    public async Task AnOldDatabase_GivesTheOpsAndSupportAdminsTheirDefaults()
    {
        await MakeAnOldDatabaseAsync();

        await StartAsync();

        Assert.Equal(Expected(AdminRoles.OpsAdmin), await SectionsOfAsync(AdminRoles.OpsAdmin));
        Assert.Equal(Expected(AdminRoles.SupportAdmin), await SectionsOfAsync(AdminRoles.SupportAdmin));
        Assert.Equal(DefaultAdminAccessSeeder.AllSections.Count, (await SectionsOfAsync(AdminRoles.SuperAdmin)).Count);
    }

    [Fact]
    public async Task AGrantChangedLater_StaysChangedOnTheNextStart()
    {
        await MakeAnOldDatabaseAsync();
        await StartAsync();

        await ExecuteAsync("""DELETE FROM "AdminSectionAccesses" WHERE "RoleName" = 'cypmd_support_admin' AND "SectionKey" = 'impersonation';""");
        await StartAsync();

        Assert.Equal(["view-window-requests"], await SectionsOfAsync(AdminRoles.SupportAdmin));
    }

    [Fact]
    public async Task ANewDatabase_StaysEmpty_SoTheSeederWritesTheDefaults()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();
        Assert.Empty(await SectionsOfAsync(AdminRoles.ContentAdmin));
        Assert.Empty(await SectionsOfAsync(AdminRoles.OpsAdmin));

        await StartAsync();

        Assert.Equal(Expected(AdminRoles.ContentAdmin), await SectionsOfAsync(AdminRoles.ContentAdmin));
        Assert.Equal(Expected(AdminRoles.OpsAdmin), await SectionsOfAsync(AdminRoles.OpsAdmin));
        Assert.Equal(Expected(AdminRoles.SupportAdmin), await SectionsOfAsync(AdminRoles.SupportAdmin));
    }
}
