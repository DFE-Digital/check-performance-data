using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Makes the subscriber insert race happen on purpose. Just before the context saves a new
/// subscriber, a second connection commits a row with the same identity: the address for an
/// anonymous row, or the DfE Sign-in subject for a signed-in row. The save then fails on the
/// unique index, exactly as when two requests pass the "does it exist?" check at the same time.
/// It fires once.
/// </summary>
internal sealed class RacingSubscriberInsert(string connectionString) : SaveChangesInterceptor
{
    private bool _fired;

    public Guid? RacedId { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var added = eventData.Context?.ChangeTracker.Entries<Subscriber>()
            .FirstOrDefault(e => e.State == EntityState.Added)?.Entity;
        if (_fired || added is null) return result;
        _fired = true;

        RacedId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO subscribers (id, user_sub, email_normalised, origin, confirmed_at_utc, created_at_utc)
            VALUES (@id, @sub, @email, @origin, @confirmed, now())
            """, connection);
        insert.Parameters.AddWithValue("id", RacedId.Value);
        insert.Parameters.AddWithValue("sub", (object?)added.UserSub ?? DBNull.Value);
        insert.Parameters.AddWithValue("email", added.EmailNormalised);
        insert.Parameters.AddWithValue("origin", added.Origin);
        insert.Parameters.AddWithValue("confirmed", (object?)added.ConfirmedAtUtc ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }
}
