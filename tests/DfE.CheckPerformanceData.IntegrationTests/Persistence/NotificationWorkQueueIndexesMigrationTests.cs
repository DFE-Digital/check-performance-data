using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DfE.CheckPerformanceData.IntegrationTests.Persistence;

// The migration that gives the subscriber address its two indexes and the outbox its in-progress
// index. Reads pg_indexes after the migration and after a roll-back, so the database itself, not the
// model, is what is checked.
public sealed class NotificationWorkQueueIndexesMigrationTests : IAsyncLifetime
{
    private const string MigrationSuffix = "_AddNotificationWorkQueueIndexes";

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

    private async Task InsertSubscriberAsync(string email, string? userSub)
    {
        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO subscribers (id, user_sub, email_normalised, origin, created_at_utc)
            VALUES (@id, @sub, @email, 'Test', now())
            """;
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("sub", (object?)userSub ?? DBNull.Value);
        cmd.Parameters.AddWithValue("email", email);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task AfterMigrating_TheAddressHasAUniqueAnonymousIndexAndAPlainIndex()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var unique = await IndexDefAsync("ux_subscribers_email_anonymous");
        Assert.NotNull(unique);
        Assert.Contains("CREATE UNIQUE INDEX", unique);
        Assert.Contains("(email_normalised)", unique);
        Assert.Contains("WHERE (user_sub IS NULL)", unique);

        var plain = await IndexDefAsync("ix_subscribers_email_normalised");
        Assert.NotNull(plain);
        Assert.DoesNotContain("UNIQUE", plain);
        Assert.Contains("(email_normalised)", plain);
        Assert.DoesNotContain("WHERE", plain);
    }

    [Fact]
    public async Task AfterMigrating_InProgressRecipientRowsHaveTheirOwnPartialIndex()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var sending = await IndexDefAsync("ix_notification_send_recipients_sending");
        Assert.NotNull(sending);
        Assert.Contains("(claimed_at_utc)", sending);
        Assert.Contains("WHERE ((status)::text = 'Sending'::text)", sending);

        // The waiting rows keep the partial index they already had.
        var pending = await IndexDefAsync("ix_notification_send_recipients_claimable");
        Assert.NotNull(pending);
        Assert.Contains("WHERE ((status)::text = 'Pending'::text)", pending);
    }

    [Fact]
    public async Task AfterMigrating_TwoAnonymousRowsCannotShareAnAddress_ButTwoSignedInRowsCan()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        await InsertSubscriberAsync("shared-signed-in@example.test", "sub-a");
        await InsertSubscriberAsync("shared-signed-in@example.test", "sub-b");

        await InsertSubscriberAsync("shared-anonymous@example.test", null);
        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => InsertSubscriberAsync("shared-anonymous@example.test", null));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_subscribers_email_anonymous", ex.ConstraintName);
    }

    [Fact]
    public async Task RollingBack_RestoresTheSingleUniqueIndexAndDropsTheNewOnes()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var all = ctx.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        await ctx.Database.GetService<IMigrator>().MigrateAsync(all[all.IndexOf(target) - 1]);

        var restored = await IndexDefAsync("ix_subscribers_email_normalised");
        Assert.NotNull(restored);
        Assert.Contains("CREATE UNIQUE INDEX", restored);
        Assert.Contains("WHERE (user_sub IS NULL)", restored);
        Assert.Null(await IndexDefAsync("ux_subscribers_email_anonymous"));
        Assert.Null(await IndexDefAsync("ix_notification_send_recipients_sending"));
    }
}
