using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The migration that replaces the single published flag with a publish window. Proves the backfill
// reproduces exactly what the flag pointed at, that the untouched-seed publish only fires for a row
// nobody has ever saved, and that rolling back restores the flag on the same row. Every date is
// relative to the moment the test runs, never a literal, following the fixed-date lesson.
public sealed class EmailTemplatePublishWindowMigrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private PortalDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), npgsql => npgsql.EnableRetryOnFailure())
            .Options, new FakeCurrentUserService());

    private static string FindPrevious(List<string> all, string targetSuffix)
    {
        var target = all.Single(m => m.EndsWith(targetSuffix, StringComparison.Ordinal));
        return all[all.IndexOf(target) - 1];
    }

    private async Task MigrateToPreviousAsync(IMigrator migrator, List<string> all) =>
        await migrator.MigrateAsync(FindPrevious(all, "_AddEmailTemplatePublishWindows"));

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        return conn;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task ThePublishedVersion_IsStillTheOneSent_AfterMigrating()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'mig-1', 'Migration test', 'PagePublished', now(), 'admin', now(), 'admin');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by, published_at_utc, published_by)
                VALUES
                    ('{v1}', '{templateId}', 1, false, 's1', 'b1', 0, now() - interval '2 hours', 'admin', now() - interval '2 hours', 'admin'),
                    ('{v2}', '{templateId}', 2, true,  's2', 'b2', 0, now() - interval '10 minutes', 'admin', now() - interval '10 minutes', 'admin');
                """);
        }

        await migrator.MigrateAsync(all[all.IndexOf(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows"))) ]);

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = """
            SELECT version_id, publish_from_utc, publish_to_utc
            FROM email_template_versions WHERE email_template_id = @t ORDER BY version_id
            """;
        cmd.Parameters.AddWithValue("t", templateId);
        await using var reader = await cmd.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.False(reader.IsDBNull(1));
        Assert.False(reader.IsDBNull(2)); // v1 now has an end: when v2 started.

        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.False(reader.IsDBNull(1));
        Assert.True(reader.IsDBNull(2)); // v2 is still open.
    }

    [Fact]
    public async Task ANeverPublishedDraft_StaysADraft()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var v3 = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'mig-2', 'Migration test 2', 'PagePublished', now(), 'admin', now(), 'admin');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by)
                VALUES ('{v3}', '{templateId}', 1, false, 's', 'b', 0, now(), 'admin');
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT publish_from_utc, publish_to_utc FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", v3);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.IsDBNull(0));
        Assert.True(reader.IsDBNull(1));
    }

    [Theory]
    [InlineData("page-changed")]
    [InlineData("list-signup-confirmation")]
    public async Task AnUntouchedSeededDraft_IsPublished(string key)
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', '{key}', 'Seeded', 'PagePublished', now(), 'system', now(), 'system');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by)
                VALUES ('{versionId}', '{templateId}', 1, false, 's', 'b', 0, now(), 'system');
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT publish_from_utc, published_by FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", versionId);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.False(reader.IsDBNull(0));
        Assert.Equal("system", reader.GetString(1));
    }

    [Fact]
    public async Task ASeededDraftSomeoneSaved_IsLeftUnpublished()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'page-changed', 'Seeded', 'PagePublished', now(), 'system', now(), 'system');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version,
                     created_at_utc, created_by, updated_at_utc)
                VALUES ('{versionId}', '{templateId}', 1, false, 's', 'b', 0, now(), 'system', now());
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT publish_from_utc FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", versionId);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.IsDBNull(0));
    }

    [Fact]
    public async Task ASeededTemplateSomeoneRenamed_IsLeftUnpublished()
    {
        // The template row itself carries the "untouched" signal (created_by/updated_by), not just
        // its version: renaming a seeded template updates the template row's updated_by away from
        // 'system', so this must be excluded the same way a saved draft already is.
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'page-changed', 'Renamed by an admin', 'PagePublished', now(), 'system', now(), 'admin');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by)
                VALUES ('{versionId}', '{templateId}', 1, false, 's', 'b', 0, now(), 'system');
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT publish_from_utc FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", versionId);
        Assert.True(await cmd.ExecuteScalarAsync() is DBNull);
    }

    [Fact]
    public async Task ASeededTemplateWithASecondVersion_IsLeftUnpublished()
    {
        // The template row can still look entirely untouched (an extra version can exist without
        // anyone ever saving text or renaming anything) — the migration's own single-version count
        // check is what has to catch this case, not the created_by/updated_by columns.
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'page-changed', 'Seeded', 'PagePublished', now(), 'system', now(), 'system');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by)
                VALUES
                    ('{v1}', '{templateId}', 1, false, 's', 'b', 0, now(), 'system'),
                    ('{v2}', '{templateId}', 2, false, 's2', 'b2', 0, now(), 'system');
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM email_template_versions WHERE email_template_id = @id AND publish_from_utc IS NOT NULL";
        cmd.Parameters.AddWithValue("id", templateId);
        Assert.Equal(0L, await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task ANonSystemTemplateThatLooksUntouched_IsLeftUnpublished()
    {
        // Matches every "untouched seed" signal (created_by/updated_by, single version, version
        // created_by, minor_version) except the one that actually matters: its key is not one of the
        // two templates this migration seeds. A custom template an admin created and never touched
        // must never be silently published just because it happens to look the same shape.
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        await MigrateToPreviousAsync(migrator, all);

        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'mig-lookalike', 'Custom template', 'PagePublished', now(), 'system', now(), 'system');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by)
                VALUES ('{versionId}', '{templateId}', 1, false, 's', 'b', 0, now(), 'system');
                """);
        }

        await migrator.MigrateAsync(all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows")));

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT publish_from_utc FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", versionId);
        Assert.True(await cmd.ExecuteScalarAsync() is DBNull);
    }

    [Fact]
    public async Task ATemplateWithNothingCurrentlyPublished_ButAPastPublishTimestamp_AbortsTheMigration()
    {
        // The old flag model has no unpublish, so this state cannot arise through the application
        // itself — but the fail-closed check must catch it by construction, not by trusting that
        // callers never produce it.
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        var previous = FindPrevious(all, "_AddEmailTemplatePublishWindows");
        var target = all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows"));
        await migrator.MigrateAsync(previous);

        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'mig-orphan', 'Orphan test', 'PagePublished', now(), 'admin', now(), 'admin');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version,
                     created_at_utc, created_by, published_at_utc, published_by)
                VALUES ('{versionId}', '{templateId}', 1, false, 's', 'b', 0,
                    now() - interval '2 hours', 'admin', now() - interval '2 hours', 'admin');
                """);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(target));

        // The abort rolled back cleanly: the column this migration would have dropped is still there.
        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT is_published FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", versionId);
        Assert.Equal(false, await cmd.ExecuteScalarAsync());

        // And a clean environment still migrates forward past the same point.
        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"DELETE FROM email_template_versions WHERE id = '{versionId}';");
            await ExecAsync(conn, $"DELETE FROM email_templates WHERE id = '{templateId}';");
        }
        await migrator.MigrateAsync(target);
    }

    [Fact]
    public async Task TheMigrationCanBeRolledBack_AndTheSameVersionIsPublishedAgain()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        var previous = FindPrevious(all, "_AddEmailTemplatePublishWindows");
        var target = all.Single(m => m.EndsWith("_AddEmailTemplatePublishWindows"));
        await migrator.MigrateAsync(previous);

        var templateId = Guid.NewGuid();
        var v1 = Guid.NewGuid();

        await using (var conn = await OpenAsync())
        {
            await ExecAsync(conn, $"""
                INSERT INTO email_templates (id, key, name, trigger, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES ('{templateId}', 'mig-3', 'Roll back test', 'PagePublished', now(), 'admin', now(), 'admin');

                INSERT INTO email_template_versions
                    (id, email_template_id, version_id, is_published, subject, body, minor_version, created_at_utc, created_by, published_at_utc, published_by)
                VALUES ('{v1}', '{templateId}', 1, true, 's', 'b', 0, now() - interval '1 hour', 'admin', now() - interval '1 hour', 'admin');
                """);
        }

        await migrator.MigrateAsync(target);
        await migrator.MigrateAsync(previous);

        await using var read = await OpenAsync();
        await using var cmd = read.CreateCommand();
        cmd.CommandText = "SELECT is_published FROM email_template_versions WHERE id = @id";
        cmd.Parameters.AddWithValue("id", v1);
        var isPublished = await cmd.ExecuteScalarAsync();
        Assert.Equal(true, isPublished);

        // The unique index is back too — the down migration recreates it.
        await using var indexCmd = read.CreateCommand();
        indexCmd.CommandText = """
            SELECT 1 FROM pg_indexes
            WHERE tablename = 'email_template_versions' AND indexname = 'ux_email_template_versions_one_published'
            """;
        Assert.NotNull(await indexCmd.ExecuteScalarAsync());

        // And it migrates forward cleanly again.
        await migrator.MigrateAsync(target);
    }
}
