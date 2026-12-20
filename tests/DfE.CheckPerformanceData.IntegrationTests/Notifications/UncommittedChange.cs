using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Holds a change to one row (a list delete or close, a link revoke, a template archive) in an
/// open transaction on its own connection, so a test can start the code under test while the
/// change is not yet committed, then commit it. A plain UPDATE takes a lock that a foreign key check does not wait for, so without a
/// lock of its own the membership insert finishes first and survives the delete.
/// </summary>
internal sealed class UncommittedChange : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly string _connectionString;

    private UncommittedChange(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string connectionString)
    {
        _connection = connection;
        _transaction = transaction;
        _connectionString = connectionString;
    }

    public static Task<UncommittedChange> DeleteAsync(string connectionString, Guid listId) =>
        StartAsync(connectionString, listId, "deleted_at_utc = now()");

    public static Task<UncommittedChange> CloseAsync(string connectionString, Guid listId) =>
        StartAsync(connectionString, listId, "is_active = false");

    /// <summary>Saves a list's name setting, as an admin does.</summary>
    public static Task<UncommittedChange> SetNameCollectionAsync(
        string connectionString, Guid listId, string nameCollection) =>
        StartAsync(connectionString, listId, $"name_collection = '{nameCollection}'");

    /// <summary>Archives an email template, as an archive does.</summary>
    public static Task<UncommittedChange> ArchiveTemplateAsync(string connectionString, Guid templateId) =>
        StartAsync(connectionString, templateId, "", """
            UPDATE email_templates SET archived_at_utc = now() WHERE id = @id
            """);

    /// <summary>Ends the window of every version of an email template at <paramref name="endUtc"/>,
    /// as a cancel or a newer publish ends the live version's window.</summary>
    public static async Task<UncommittedChange> EndTemplateVersionsAsync(
        string connectionString, Guid templateId, DateTime endUtc)
    {
        var change = await StartAsync(connectionString, templateId, "", """
            SELECT 1 FROM email_templates WHERE id = @id
            """);
        await change.RunAsync(
            "UPDATE email_template_versions SET publish_to_utc = @end WHERE email_template_id = @id AND deleted_at_utc IS NULL",
            templateId, endUtc);
        return change;
    }

    private async Task RunAsync(string sql, Guid id, DateTime value)
    {
        await using var cmd = _connection.CreateCommand();
        cmd.Transaction = _transaction;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("end", value);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Revokes every live confirm link of a subscriber, as an unsubscribe does.</summary>
    public static Task<UncommittedChange> RevokeConfirmLinksAsync(string connectionString, Guid subscriberId) =>
        StartAsync(connectionString, subscriberId, "", """
            UPDATE subscriber_tokens SET revoked_at_utc = now()
            WHERE subscriber_id = @id AND scope = 'ConfirmAddress' AND used_at_utc IS NULL AND revoked_at_utc IS NULL
            """);

    private static async Task<UncommittedChange> StartAsync(
        string connectionString, Guid listId, string set, string? sql = null)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql ?? $"UPDATE mailing_lists SET {set} WHERE id = @id";
        cmd.Parameters.AddWithValue("id", listId);
        await cmd.ExecuteNonQueryAsync();
        return new UncommittedChange(connection, transaction, connectionString);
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
