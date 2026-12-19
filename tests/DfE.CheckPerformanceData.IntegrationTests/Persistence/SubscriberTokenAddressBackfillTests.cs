using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// Tokens already stored when tokens gained their own address get the address of the subscriber they
// name. Own container, because the test applies the migration chain only part-way.
public sealed class SubscriberTokenAddressBackfillTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private const string Before = "20261212215951_GrantNotificationSendSections";
    private const string Target = "AddSubscriberTokenAddress";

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

    private async Task<Dictionary<string, string>> AddressesAsync()
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT token_hash, email_normalised FROM subscriber_tokens";
        var rows = new Dictionary<string, string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) rows[reader.GetString(0)] = reader.GetString(1);
        return rows;
    }

    private Task InsertSubscriberAsync(Guid id, string email) =>
        ExecuteAsync($"""
            INSERT INTO subscribers (id, email_normalised, origin, created_at_utc)
            VALUES ('{id}', '{email}', 'SignedIn', now());
            """);

    private Task InsertTokenAsync(Guid subscriberId, string hash, string scope) =>
        ExecuteAsync($"""
            INSERT INTO subscriber_tokens (id, subscriber_id, token_hash, scope, created_at_utc)
            VALUES (gen_random_uuid(), '{subscriberId}', '{hash}', '{scope}', now());
            """);

    private static async Task MigrateToTargetAsync(IMigrator migrator, PortalDbContext ctx)
    {
        var target = ctx.Database.GetMigrations().Single(m => m.EndsWith("_" + Target, StringComparison.Ordinal));
        await migrator.MigrateAsync(target);
    }

    [Fact]
    public async Task Existing_tokens_get_the_current_address_of_their_subscriber()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InsertSubscriberAsync(first, "first@school.test");
        await InsertSubscriberAsync(second, "second@school.test");
        await InsertTokenAsync(first, "first-all", "UnsubscribeAll");
        await InsertTokenAsync(first, "first-confirm", "ConfirmAddress");
        await InsertTokenAsync(second, "second-page", "UnsubscribePage");

        await MigrateToTargetAsync(migrator, ctx);

        var addresses = await AddressesAsync();
        Assert.Equal("first@school.test", addresses["first-all"]);
        Assert.Equal("first@school.test", addresses["first-confirm"]);
        Assert.Equal("second@school.test", addresses["second-page"]);
    }

    [Fact]
    public async Task The_migration_runs_on_an_empty_token_table_and_the_column_is_required()
    {
        await using var ctx = CreateContext();
        var migrator = ctx.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        await MigrateToTargetAsync(migrator, ctx);

        Assert.Empty(await AddressesAsync());
        var subscriberId = Guid.NewGuid();
        await InsertSubscriberAsync(subscriberId, "later@school.test");
        await Assert.ThrowsAsync<PostgresException>(() => InsertTokenAsync(subscriberId, "no-address", "UnsubscribeAll"));
    }
}
