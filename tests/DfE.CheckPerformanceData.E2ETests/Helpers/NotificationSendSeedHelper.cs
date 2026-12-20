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

    /// <summary>
    /// Opens the test database, or skips the test with the reason when it cannot be reached (the
    /// CI job runs against a review app with no reachable Postgres). The caller must be a
    /// <c>[SkippableFact]</c> or <c>[SkippableTheory]</c>, so the test is reported Skipped with
    /// the reason rather than failing.
    /// </summary>
    public static async Task<NpgsqlConnection> ConnectAsync()
    {
        var conn = await TryConnectAsync();
        Skip.If(conn is null, UnavailableReason);
        return conn!;
    }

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
    /// Inserts one confirmed, signed-in subscriber, one page, and a send against that page with
    /// one <c>Sent</c> recipient row addressed to the subscriber. Returns the send id, so a caller
    /// can navigate straight to its drill-in. Both the subject and the page title carry
    /// <paramref name="subjectPrefix"/> followed by a long, unbroken token — a stand-in for a URL
    /// an editor might paste into either field — so a viewport test using either value exercises
    /// text wrapping rather than only the ordinary, space-separated case.
    /// </summary>
    public static async Task<Guid> SeedSentSendAsync(NpgsqlConnection conn, string subjectPrefix)
    {
        var subscriberId = Guid.NewGuid();
        var sendId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();
        var pageNodeId = Guid.NewGuid();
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

        // A page title with the same shape of long, unbroken token as the subject — the send
        // history's drill-in shows this value in the same wrapping form as the subject, so a
        // viewport check that only ever seeds a short title never actually exercises it.
        await using (var cmd = conn.CreateCommand())
        {
            // false/false: this row exists only for the send-history drill-in to render its title
            // — it must not surface in site navigation or search while other tests run alongside it.
            cmd.CommandText = """
                INSERT INTO "PageNodes"
                    ("Id","Segment","Path","SortOrder","Title","PageType","ShowInMenu","AppearInSearch","CreatedDate","UpdatedDate")
                VALUES (@id, @segment, @segment, 0, @title, 'content', false, false, @now, @now)
                """;
            cmd.Parameters.AddWithValue("id", pageNodeId);
            cmd.Parameters.AddWithValue("segment", $"e2e-viewport-{pageNodeId:N}");
            cmd.Parameters.AddWithValue("title", $"{subjectPrefix}Title{pageNodeId:N}");
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO notification_sends
                    (id, kind, subject, page_node_id, created_at_utc, created_by, recipient_count, completed_at_utc)
                VALUES (@id, 'PageChanged', @subject, @pageNodeId, @now, 'e2e@school.test', 1, @now)
                """;
            cmd.Parameters.AddWithValue("id", sendId);
            cmd.Parameters.AddWithValue("subject", $"{subjectPrefix} {sendId:N}");
            cmd.Parameters.AddWithValue("pageNodeId", pageNodeId);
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

    /// <summary>
    /// Inserts one failed email log row whose subject, address, reason and body all carry a long,
    /// unbroken token, so a viewport check of the email log list and its row page exercises
    /// wrapping rather than only short, space-separated values. Returns the row id.
    /// </summary>
    public static async Task<Guid> SeedFailedEmailLogEntryAsync(NpgsqlConnection conn, string subjectPrefix)
    {
        var id = Guid.NewGuid();
        var token = new string('x', 120);
        var subject = $"{subjectPrefix} https://example.org/{token}";

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO email_log_entries
                (id, created_at_utc, source, template_key, recipient, subject, template_id, personalisation,
                 outcome, outcome_detail)
            VALUES (@id, @now, 'Module', 'Generic', @recipient, @subject, @templateId, CAST(@personalisation AS jsonb),
                    'Failed', @detail)
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("now", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("recipient", $"{token}@e2e-viewport.test");
        cmd.Parameters.AddWithValue("subject", subject);
        cmd.Parameters.AddWithValue("templateId", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("personalisation",
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["subject"] = subject,
                ["body"] = $"First line\nhttps://example.org/{token}"
            }));
        cmd.Parameters.AddWithValue("detail", $"Status code 400: ValidationError {token}");
        await cmd.ExecuteNonQueryAsync();

        return id;
    }

    public static async Task CleanupEmailLogEntryAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM email_log_entries WHERE id = @id";
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task CleanupAsync(NpgsqlConnection conn, Guid sendId)
    {
        Guid? pageNodeId = null;
        await using (var read = conn.CreateCommand())
        {
            read.CommandText = "SELECT page_node_id FROM notification_sends WHERE id = @id";
            read.Parameters.AddWithValue("id", sendId);
            var result = await read.ExecuteScalarAsync();
            if (result is Guid id) pageNodeId = id;
        }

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

        if (pageNodeId is { } page)
        {
            await using var pageCmd = conn.CreateCommand();
            pageCmd.CommandText = """DELETE FROM "PageNodes" WHERE "Id" = @id""";
            pageCmd.Parameters.AddWithValue("id", page);
            await pageCmd.ExecuteNonQueryAsync();
        }
    }
}
