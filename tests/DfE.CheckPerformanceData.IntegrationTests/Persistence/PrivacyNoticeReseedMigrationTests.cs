using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The migration that refreshes the privacy notice. A block that is still the old seed (one version,
// with the review notes every old default text carried) is deleted, so the page seeds the current
// text. Any other block keeps its wording and loses only the review notes the old default text
// showed on the page.
public sealed class PrivacyNoticeReseedMigrationTests : IAsyncLifetime
{
    private const string Note =
        "@* REVIEW BEFORE GO-LIVE: the Email updates section needs DPO sign-off before it is published. *@";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private PortalDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), npgsql => npgsql.EnableRetryOnFailure())
            .Options, new FakeCurrentUserService());

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<int> BlockAsync(NpgsqlConnection conn, string key, string value, int versions)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "ContentBlocks" ("ContentId", "Key", "BlockType", "Value", "ValuePlainText",
                                         "AppearInSearch", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), @key, 'Content', @value, @value, true, now(), now())
            RETURNING "Id";
            """;
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("value", value);
        var id = (int)(await cmd.ExecuteScalarAsync())!;
        for (var n = 1; n <= versions; n++)
        {
            await using var version = conn.CreateCommand();
            version.CommandText = """
                INSERT INTO "ContentBlockVersions" ("ContentBlockId", "Value", "VersionNumber", "CreatedAt")
                VALUES (@id, @value, @n, now());
                """;
            version.Parameters.AddWithValue("id", id);
            version.Parameters.AddWithValue("value", value);
            version.Parameters.AddWithValue("n", n);
            await version.ExecuteNonQueryAsync();
        }
        return id;
    }

    private static async Task<(string Value, string Plain)?> ReadAsync(NpgsqlConnection conn, int id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """SELECT "Value", "ValuePlainText" FROM "ContentBlocks" WHERE "Id" = @id""";
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    [Fact]
    public async Task UneditedBlocksGo_AnEditedBlockStays_WithoutItsReviewNotes()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_ReseedUneditedPrivacyNotice", StringComparison.Ordinal));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        int seededV2, edited, otherBlock;
        await using (var conn = await OpenAsync())
        {
            seededV2 = await BlockAsync(conn, "privacy-v2", $"<h1>Notice</h1>\n{Note}", versions: 1);
            // Saved by an admin twice after the seed: three versions.
            edited = await BlockAsync(conn, "privacy",
                $"<h1>Notice</h1>\n{Note}\n<p>An admin's wording, with * an asterisk.</p>\n" +
                "@* REVIEW BEFORE GO-LIVE: confirm the named DPO is current before publishing. *@\n<p>End</p>",
                versions: 3);
            otherBlock = await BlockAsync(conn, "home-intro", $"<p>{Note} kept: not the privacy notice</p>", versions: 1);
        }

        await migrator.MigrateAsync(target);

        await using var read = await OpenAsync();
        Assert.Null(await ReadAsync(read, seededV2));
        var kept = await ReadAsync(read, edited);
        Assert.NotNull(kept);
        Assert.DoesNotContain("REVIEW BEFORE", kept!.Value.Value);
        Assert.DoesNotContain("REVIEW BEFORE", kept.Value.Plain);
        Assert.Contains("<p>An admin's wording, with * an asterisk.</p>", kept.Value.Value);
        Assert.Contains("<p>End</p>", kept.Value.Value);
        Assert.Contains("REVIEW BEFORE", (await ReadAsync(read, otherBlock))!.Value.Value);
    }

    [Fact]
    public async Task AnUneditedPrivacyBlock_IsDeleted_WithItsVersion()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_ReseedUneditedPrivacyNotice", StringComparison.Ordinal));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        int seeded;
        await using (var conn = await OpenAsync())
        {
            seeded = await BlockAsync(conn, "privacy", $"<h1>Notice</h1>\n{Note}", versions: 1);
        }

        await migrator.MigrateAsync(target);

        await using var read = await OpenAsync();
        Assert.Null(await ReadAsync(read, seeded));
        await using var cmd = read.CreateCommand();
        cmd.CommandText = $"""SELECT count(*) FROM "ContentBlockVersions" WHERE "ContentBlockId" = {seeded}""";
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
    }

    // Content staging and an admin's create both make a block with one version. Their text is an
    // approved notice, not the seed: it carries no review notes. It must survive, search settings
    // and all.
    [Theory]
    [InlineData("privacy", 1)]
    [InlineData("privacy", 0)]
    [InlineData("privacy-v2", 1)]
    public async Task AnImportedOrCreatedNotice_WithOneVersionAndNoReviewNotes_IsKept(string key, int versions)
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_ReseedUneditedPrivacyNotice", StringComparison.Ordinal));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        const string approved = "<h1>Privacy notice</h1><p>The approved wording.</p>";
        int imported;
        await using (var conn = await OpenAsync())
        {
            imported = await BlockAsync(conn, key, approved, versions);
        }

        await migrator.MigrateAsync(target);

        await using var read = await OpenAsync();
        Assert.Equal(approved, (await ReadAsync(read, imported))?.Value);
        await using var cmd = read.CreateCommand();
        cmd.CommandText = $"""SELECT count(*) FROM "ContentBlockVersions" WHERE "ContentBlockId" = {imported}""";
        Assert.Equal((long)versions, (long)(await cmd.ExecuteScalarAsync())!);
    }
}
