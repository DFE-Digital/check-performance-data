using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

// Seeds a real send and one recipient row directly in Postgres, the same way
// ChangeRequestProbeHelper reaches the app's own database — the notifications module has no
// UI or test-data-admin path that mints a genuine send without waiting on the worker to drain it,
// and driving one through the full publish-and-notify flow just to get one row on screen would
// make a rendering test depend on the outbox job's timing.
public static class NotificationSendSeedHelper
{
    private const string LocalFallbackConnectionString =
        "Host=localhost;Port=5432;Database=cypd;Username=postgres;Password=postgres";

    public const string UnavailableReason =
        "Cannot reach Postgres (notification tables): the probe is only meaningful where the "
        + "test process can connect to the app's DB — the local compose stack (docker-compose "
        + "`db:` service on localhost:5432, or CPD_E2E_DB). In CI the E2E job runs against a "
        + "deployed AKS review app with no reachable local Postgres, so this seed is skipped.";

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("CPD_E2E_DB") is { Length: > 0 } cs
            ? cs
            : LocalFallbackConnectionString;

    public static async Task<NpgsqlConnection?> TryConnectAsync()
    {
        var conn = new NpgsqlConnection(ConnectionString);
        try
        {
            await conn.OpenAsync();
            return conn;
        }
        catch (NpgsqlException)
        {
            await conn.DisposeAsync();
            return null;
        }
    }

    /// <summary>
    /// Inserts one confirmed, signed-in subscriber and a send with one <c>Sent</c> recipient row
    /// addressed to them. Returns the send id, so a caller can navigate straight to its drill-in.
    /// The subject is <paramref name="subjectPrefix"/> followed by the send id with its dashes
    /// stripped — a deliberate long, unbroken token (a stand-in for a URL an editor might paste
    /// into a subject line), so a viewport test using this subject exercises text wrapping rather
    /// than only the ordinary, space-separated case.
    /// </summary>
    public static async Task<Guid> SeedSentSendAsync(NpgsqlConnection conn, string subjectPrefix)
    {
        var subscriberId = Guid.NewGuid();
        var sendId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var email = $"{Guid.NewGuid():N}@e2e-viewport.test";

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO subscribers
                    (id, user_sub, email_normalised, origin, confirmed_at_utc, digest_cadence, created_at_utc)
                VALUES (@id, @sub, @email, 'SignedIn', @now, 'Immediate', @now)
                """;
            cmd.Parameters.AddWithValue("id", subscriberId);
            cmd.Parameters.AddWithValue("sub", $"dsi-{subscriberId:N}");
            cmd.Parameters.AddWithValue("email", email);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO notification_sends
                    (id, kind, subject, created_at_utc, created_by, recipient_count, completed_at_utc)
                VALUES (@id, 'PageChanged', @subject, @now, 'e2e@school.test', 1, @now)
                """;
            cmd.Parameters.AddWithValue("id", sendId);
            cmd.Parameters.AddWithValue("subject", $"{subjectPrefix} {sendId:N}");
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, notify_message_id, attempts,
                     created_at_utc, sent_at_utc)
                VALUES (@id, @sendId, @subscriberId, 'Sent', @notifyId, 1, @now, @now)
                """;
            cmd.Parameters.AddWithValue("id", recipientId);
            cmd.Parameters.AddWithValue("sendId", sendId);
            cmd.Parameters.AddWithValue("subscriberId", subscriberId);
            cmd.Parameters.AddWithValue("notifyId", $"e2e-{recipientId:N}");
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        return sendId;
    }

    public static async Task CleanupAsync(NpgsqlConnection conn, Guid sendId)
    {
        await using (var recipients = conn.CreateCommand())
        {
            recipients.CommandText = "DELETE FROM notification_send_recipients WHERE notification_send_id = @id";
            recipients.Parameters.AddWithValue("id", sendId);
            await recipients.ExecuteNonQueryAsync();
        }

        await using (var subscribers = conn.CreateCommand())
        {
            subscribers.CommandText = "DELETE FROM subscribers WHERE email_normalised LIKE @pattern";
            subscribers.Parameters.AddWithValue("pattern", "%@e2e-viewport.test");
            await subscribers.ExecuteNonQueryAsync();
        }

        await using (var send = conn.CreateCommand())
        {
            send.CommandText = "DELETE FROM notification_sends WHERE id = @id";
            send.Parameters.AddWithValue("id", sendId);
            await send.ExecuteNonQueryAsync();
        }
    }
}
