using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// Tokens already stored when emailed links gained an expiry get one from the migration: twelve months
// after they were minted. A confirm link already has its own expiry and keeps it. Own container,
// because the test applies the migration chain only part-way.
public sealed class SubscriberTokenExpiryBackfillTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private const string Before = "20261208192733_MaskEmailLogTokenLinks";
    private const string Target = "20261211111410_AddSubscriberTokenExpiry";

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

    private async Task<Dictionary<string, DateTime?>> ExpiriesAsync()
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT token_hash, expires_at_utc FROM subscriber_tokens";
        var rows = new Dictionary<string, DateTime?>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetDateTime(1);
        }
        return rows;
    }

    private Task InsertTokenAsync(Guid subscriberId, string hash, string scope, string createdAt, string? expiresAt) =>
        ExecuteAsync($"""
            INSERT INTO subscriber_tokens (id, subscriber_id, token_hash, scope, created_at_utc, expires_at_utc)
            VALUES (gen_random_uuid(), '{subscriberId}', '{hash}', '{scope}', '{createdAt}',
                    {(expiresAt is null ? "NULL" : $"'{expiresAt}'")});
            """);

    [Fact]
    public async Task Existing_emailed_link_tokens_expire_twelve_months_after_they_were_minted()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);
        var subscriberId = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO subscribers (id, email_normalised, origin, created_at_utc)
            VALUES ('{subscriberId}', 'backfill@school.test', 'SignedIn', now());
            """);
        await InsertTokenAsync(subscriberId, "all", "UnsubscribeAll", "2026-03-01 10:00:00+00", null);
        await InsertTokenAsync(subscriberId, "list", "UnsubscribeList", "2026-03-02 10:00:00+00", null);
        await InsertTokenAsync(subscriberId, "page", "UnsubscribePage", "2026-03-03 10:00:00+00", null);
        await InsertTokenAsync(subscriberId, "prefs", "ManagePreferences", "2026-03-04 10:00:00+00", null);
        await InsertTokenAsync(subscriberId, "confirm", "ConfirmAddress", "2026-03-05 10:00:00+00", "2026-03-12 10:00:00+00");
        await InsertTokenAsync(subscriberId, "confirm-unset", "ConfirmAddress", "2026-03-06 10:00:00+00", null);
        await InsertTokenAsync(subscriberId, "already-set", "UnsubscribeAll", "2026-03-07 10:00:00+00", "2030-01-01 00:00:00+00");

        await migrator.MigrateAsync(Target);

        var expiries = await ExpiriesAsync();
        Assert.Equal(new DateTime(2027, 3, 1, 10, 0, 0, DateTimeKind.Utc), expiries["all"]);
        Assert.Equal(new DateTime(2027, 3, 2, 10, 0, 0, DateTimeKind.Utc), expiries["list"]);
        Assert.Equal(new DateTime(2027, 3, 3, 10, 0, 0, DateTimeKind.Utc), expiries["page"]);
        Assert.Equal(new DateTime(2027, 3, 4, 10, 0, 0, DateTimeKind.Utc), expiries["prefs"]);
        // A confirm link keeps the short life it was given, and one with none is left for its own rules.
        Assert.Equal(new DateTime(2026, 3, 12, 10, 0, 0, DateTimeKind.Utc), expiries["confirm"]);
        Assert.Null(expiries["confirm-unset"]);
        Assert.Equal(new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), expiries["already-set"]);
    }

    [Fact]
    public async Task The_migration_runs_on_an_empty_token_table()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        await migrator.MigrateAsync(Target);

        Assert.Empty(await ExpiriesAsync());
    }
}
