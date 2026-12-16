using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Holds a change to one mailing list row (a delete or a close) in an open transaction on its own
/// connection, so a test can start a join or a confirm while the change is not yet committed, then
/// commit it. A plain UPDATE takes a lock that a foreign key check does not wait for, so without a
/// lock of its own the membership insert finishes first and survives the delete.
/// </summary>
internal sealed class UncommittedListChange : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly string _connectionString;

    private UncommittedListChange(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string connectionString)
    {
        _connection = connection;
        _transaction = transaction;
        _connectionString = connectionString;
    }

    public static Task<UncommittedListChange> DeleteAsync(string connectionString, Guid listId) =>
        StartAsync(connectionString, listId, "deleted_at_utc = now()");

    public static Task<UncommittedListChange> CloseAsync(string connectionString, Guid listId) =>
        StartAsync(connectionString, listId, "is_active = false");

    private static async Task<UncommittedListChange> StartAsync(string connectionString, Guid listId, string set)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"UPDATE mailing_lists SET {set} WHERE id = @id";
        cmd.Parameters.AddWithValue("id", listId);
        await cmd.ExecuteNonQueryAsync();
        return new UncommittedListChange(connection, transaction, connectionString);
    }

    /// <summary>
    /// Runs <paramref name="work"/> while the change is open, waits until it either finishes or
    /// parks on a row lock, then commits the change and returns the work's result.
    /// </summary>
    public async Task<T> CommitWhileRunningAsync<T>(Func<Task<T>> work)
    {
        var running = Task.Run(work);
        var blocked = WaitUntilABackendIsBlockedAsync();
        await Task.WhenAny(running, blocked);
        await _transaction.CommitAsync();
        return await running;
    }

    private async Task WaitUntilABackendIsBlockedAsync()
    {
        await using var probe = new NpgsqlConnection(_connectionString);
        await probe.OpenAsync();
        for (var i = 0; i < 100; i++)
        {
            await using var cmd = probe.CreateCommand();
            cmd.CommandText = """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                """;
            if ((long)(await cmd.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(50);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
