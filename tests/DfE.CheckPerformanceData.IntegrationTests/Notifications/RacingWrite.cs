using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Makes a write race happen on purpose. Just before the context first saves a new or changed
/// <typeparamref name="TEntity"/>, a second connection runs the given SQL, which commits the
/// conflicting write that a parallel request would have made. It fires once.
/// </summary>
internal sealed class RacingWrite<TEntity>(string connectionString, Func<TEntity, (string Sql, object[] Args)> racer)
    : SaveChangesInterceptor where TEntity : class
{
    private bool _fired;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var added = eventData.Context?.ChangeTracker.Entries<TEntity>()
            .FirstOrDefault(e => e.State is EntityState.Added or EntityState.Modified)?.Entity;
        if (_fired || added is null) return result;
        _fired = true;

        var (sql, args) = racer(added);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        for (var i = 0; i < args.Length; i++) command.Parameters.AddWithValue($"p{i}", args[i]);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }
}
