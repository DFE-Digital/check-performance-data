using System.Data.Common;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The preferences page when the subscriber is erased while the page is being built. The token is
/// found first, and the subscriber row is gone by the next query. The page then shows the same
/// "link has expired" result as any dead link, not an error.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class TokenPreferencesErasedMidRequestTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = $"{_subscriberId:N}@school.test", Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task GetAsync_WhenTheSubscriberIsErasedAfterTheTokenIsFound_ReturnsNull()
    {
        string token;
        await using (var mint = fixture.CreateContext())
        {
            token = await new SubscriberTokenService(mint, new Fixtures.StubSettingService()).MintAsync(_subscriberId, SubscriberTokenScope.ManagePreferences);
        }

        var eraser = new EraseBeforeCadenceRead(fixture.ConnectionString, _subscriberId);
        await using var ctx = fixture.CreateRetryingContext(eraser);

        var preferences = await new TokenPreferencesService(ctx).GetAsync(token);

        Assert.True(eraser.Erased);
        Assert.Null(preferences);
    }

    // Deletes the subscriber on its own connection just before the query that reads the cadence.
    private sealed class EraseBeforeCadenceRead(string connectionString, Guid subscriberId) : DbCommandInterceptor
    {
        public bool Erased { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Erased && command.CommandText.Contains("digest_cadence", StringComparison.Ordinal))
            {
                Erased = true;
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var erase = new NpgsqlCommand("DELETE FROM subscribers WHERE id = @id", connection);
                erase.Parameters.AddWithValue("id", subscriberId);
                await erase.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }
}
