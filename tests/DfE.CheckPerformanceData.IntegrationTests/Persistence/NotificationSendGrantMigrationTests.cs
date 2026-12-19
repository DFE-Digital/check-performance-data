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

// A database made before the notification-send keys were granted to editors has editor grants but
// none of these keys, and the seeder writes editor defaults only on an empty table. The
// GrantNotificationSendSections migration gives the editor role the three keys there, once. It runs
// only on a database that already has grants: a new database stays empty, so the start-up seeder
// still writes the full defaults. The admin role is topped up by the seeder, so it is not touched.
// Each test gets its own container, because each applies the chain only part-way.
public sealed class NotificationSendGrantMigrationTests : IAsyncLifetime
{
    private const string BeforeGrant = "20261212214129_AddNotificationSendRecipientsPurgedAt";
    private static readonly string[] SendKeys = ["notification-send", "notification-stats", "notification-sends"];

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

    // The grid as it was before: the editor has a CMS grant, the admin has a read key.
    private async Task MakeAnOldDatabaseAsync()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.GetService<IMigrator>().MigrateAsync(BeforeGrant);
        await ExecuteAsync("""
            INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy") VALUES
              ('cypmd_content_access_user', 'content-pages', now(), 'system'),
              ('cypmd_admin', 'content-pages', now(), 'system');
            """);
    }

    [Fact]
    public async Task AnOldDatabase_GivesTheThreeKeysToTheEditorRoleOnly()
    {
        await MakeAnOldDatabaseAsync();

        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();

        Assert.Equal(["content-pages", .. SendKeys.Order()], await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole));
        foreach (var key in SendKeys)
            Assert.DoesNotContain(key, await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole));
    }

    [Fact]
    public async Task TheGrantsAreWrittenOnce_AndStartingAgainDoesNotDuplicateThem()
    {
        await MakeAnOldDatabaseAsync();
        await StartAsync();
        await StartAsync();

        var editor = await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole);
        foreach (var key in SendKeys)
            Assert.Single(editor, key);
    }

    // An editor who already holds one key, for example ticked by hand, gets no second copy of it
    // and still gets the others.
    [Fact]
    public async Task AnOldDatabaseThatAlreadyHasOneKey_GetsNoSecondCopyAndTheRest()
    {
        await MakeAnOldDatabaseAsync();
        await ExecuteAsync("""
            INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy") VALUES
              ('cypmd_content_access_user', 'notification-send', now(), 'system');
            """);

        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();

        var editor = await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole);
        foreach (var key in SendKeys)
            Assert.Single(editor, key);
    }

    // An administrator who removed a key from the editor role after the migration keeps that change.
    [Fact]
    public async Task ARemovedGrant_IsNotWrittenBackOnStartup()
    {
        await MakeAnOldDatabaseAsync();
        await StartAsync();
        await ExecuteAsync("""DELETE FROM "AdminSectionAccesses" WHERE "RoleName" = 'cypmd_content_access_user' AND "SectionKey" = 'notification-stats';""");

        await StartAsync();

        Assert.DoesNotContain("notification-stats", await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole));
    }

    [Fact]
    public async Task ANewDatabase_StaysEmpty_SoTheSeederWritesTheFullDefaults()
    {
        await using (var ctx = CreateContext())
            await ctx.Database.MigrateAsync();
        Assert.Empty(await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole));
        Assert.Empty(await SectionsOfAsync(DefaultAdminAccessSeeder.AdminRole));

        await StartAsync();

        var editor = await SectionsOfAsync(DefaultAdminAccessSeeder.EditorRole);
        foreach (var key in SendKeys)
            Assert.Single(editor, key);
    }
}
