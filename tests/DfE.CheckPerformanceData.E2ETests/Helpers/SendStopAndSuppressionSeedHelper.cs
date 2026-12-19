using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

// Seeds the rows the stop-a-send, lift-a-suppression and email-log search tests work on, straight
// into Postgres like NotificationSendSeedHelper: the test stack has no screen that makes a send
// that is still going, a suppressed address with a known name, or log rows with a known body.
// Everything uses the reserved .test domain, and nothing seeded here can reach Notify.
public static class SendStopAndSuppressionSeedHelper
{
    public sealed record WaitingSend(Guid SendId, string Subject, IReadOnlyList<Guid> SubscriberIds);

    /// <summary>
    /// A send that is still going: <paramref name="waiting"/> recipients waiting, plus one already
    /// sent. The waiting rows are not due for 30 days, so the outbox never picks them up and
    /// nothing is handed to Notify even if sending is on.
    /// </summary>
    public static async Task<WaitingSend> SeedWaitingSendAsync(NpgsqlConnection conn, string subjectPrefix, int waiting)
    {
        var sendId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var subject = $"{subjectPrefix} {sendId:N}";
        var subscriberIds = new List<Guid>();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO notification_sends
                    (id, kind, subject, created_at_utc, created_by, recipient_count)
                VALUES (@id, 'PageChanged', @subject, @now, 'e2e@school.test', @count)
                """;
            cmd.Parameters.AddWithValue("id", sendId);
            cmd.Parameters.AddWithValue("subject", subject);
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("count", waiting + 1);
            await cmd.ExecuteNonQueryAsync();
        }

        for (var i = 0; i <= waiting; i++)
        {
            var alreadySent = i == waiting;
            var subscriberId = await InsertSubscriberAsync(conn, $"send{i}-{Guid.NewGuid():N}@e2e-sends.test", suppressed: false);
            subscriberIds.Add(subscriberId);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, notify_message_id, attempts,
                     created_at_utc, sent_at_utc, next_attempt_at_utc)
                VALUES (@id, @sendId, @subscriberId, @status, @notifyId, @attempts, @now, @sentAt, @next)
                """;
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("sendId", sendId);
            cmd.Parameters.AddWithValue("subscriberId", subscriberId);
            cmd.Parameters.AddWithValue("status", alreadySent ? "Sent" : "Pending");
            cmd.Parameters.AddWithValue("notifyId", alreadySent ? $"e2e-{Guid.NewGuid():N}" : DBNull.Value);
            cmd.Parameters.AddWithValue("attempts", alreadySent ? 1 : 0);
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("sentAt", alreadySent ? now : DBNull.Value);
            cmd.Parameters.AddWithValue("next", alreadySent ? DBNull.Value : now.AddDays(30));
            await cmd.ExecuteNonQueryAsync();
        }

        return new WaitingSend(sendId, subject, subscriberIds);
    }

    /// <summary>
    /// A finished send with <paramref name="failed"/> failed recipients and one sent. The send has
    /// no page or template, so a retried row is skipped by the outbox and never reaches Notify.
    /// </summary>
    public static async Task<WaitingSend> SeedFailedSendAsync(NpgsqlConnection conn, string subjectPrefix, int failed)
    {
        var sendId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var subject = $"{subjectPrefix} {sendId:N}";
        var subscriberIds = new List<Guid>();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO notification_sends
                    (id, kind, subject, created_at_utc, created_by, recipient_count, completed_at_utc)
                VALUES (@id, 'PageChanged', @subject, @now, 'e2e@school.test', @count, @now)
                """;
            cmd.Parameters.AddWithValue("id", sendId);
            cmd.Parameters.AddWithValue("subject", subject);
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("count", failed + 1);
            await cmd.ExecuteNonQueryAsync();
        }

        for (var i = 0; i <= failed; i++)
        {
            var alreadySent = i == failed;
            var subscriberId = await InsertSubscriberAsync(conn, $"retry{i}-{Guid.NewGuid():N}@e2e-sends.test", suppressed: false);
            subscriberIds.Add(subscriberId);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, notify_message_id, attempts,
                     created_at_utc, sent_at_utc, last_error)
                VALUES (@id, @sendId, @subscriberId, @status, @notifyId, 1, @now, @sentAt, @error)
                """;
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("sendId", sendId);
            cmd.Parameters.AddWithValue("subscriberId", subscriberId);
            cmd.Parameters.AddWithValue("status", alreadySent ? "Sent" : "Failed");
            cmd.Parameters.AddWithValue("notifyId", alreadySent ? $"e2e-{Guid.NewGuid():N}" : DBNull.Value);
            cmd.Parameters.AddWithValue("now", now);
            cmd.Parameters.AddWithValue("sentAt", alreadySent ? now : DBNull.Value);
            cmd.Parameters.AddWithValue("error", alreadySent ? DBNull.Value : "Status code 403");
            await cmd.ExecuteNonQueryAsync();
        }

        return new WaitingSend(sendId, subject, subscriberIds);
    }

    /// <summary>How many of the send's recipients are Failed, and whether a retry was audited.</summary>
    public static async Task<(long Failed, bool RetryAudited)> RetryStateAsync(NpgsqlConnection conn, Guid sendId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT (SELECT count(*) FROM notification_send_recipients WHERE notification_send_id = @id AND status = 'Failed'),
                   EXISTS (SELECT 1 FROM "AuditEntries"
                           WHERE "EntityType" = 'NotificationSend' AND "EntityId" = @key AND "Action" = 'RetryFailed')
            """;
        cmd.Parameters.AddWithValue("id", sendId);
        cmd.Parameters.AddWithValue("key", sendId.ToString());
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt64(0), reader.GetBoolean(1));
    }

    public static async Task CleanupSendAsync(NpgsqlConnection conn, WaitingSend send)
    {
        await ExecuteAsync(conn, "DELETE FROM notification_send_recipients WHERE notification_send_id = @id", send.SendId);
        await ExecuteAsync(conn, "DELETE FROM notification_sends WHERE id = @id", send.SendId);
        foreach (var id in send.SubscriberIds)
        {
            await ExecuteAsync(conn, "DELETE FROM subscribers WHERE id = @id", id);
        }
    }

    /// <summary>A confirmed subscriber whose address the bounce handling has suppressed.</summary>
    public static async Task<(Guid Id, string Email)> SeedSuppressedSubscriberAsync(NpgsqlConnection conn)
    {
        var email = $"suppressed-{Guid.NewGuid():N}@e2e-suppressed.test";
        var id = await InsertSubscriberAsync(conn, email, suppressed: true);
        return (id, email);
    }

    public static Task CleanupSubscriberAsync(NpgsqlConnection conn, Guid id) =>
        ExecuteAsync(conn, "DELETE FROM subscribers WHERE id = @id", id);

    public static async Task<bool> IsSuppressedAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT suppressed_at_utc IS NOT NULL FROM subscribers WHERE id = @id";
        cmd.Parameters.AddWithValue("id", id);
        return (bool)(await cmd.ExecuteScalarAsync() ?? throw new InvalidOperationException("Subscriber not found."));
    }

    /// <summary>How many of the send's recipients are still waiting, and how many are cancelled or skipped.</summary>
    public static async Task<(bool Stopped, long Pending)> SendStateAsync(NpgsqlConnection conn, Guid sendId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT (SELECT cancelled_at_utc IS NOT NULL FROM notification_sends WHERE id = @id),
                   (SELECT count(*) FROM notification_send_recipients WHERE notification_send_id = @id AND status = 'Pending')
            """;
        cmd.Parameters.AddWithValue("id", sendId);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetBoolean(0), reader.GetInt64(1));
    }

    /// <summary>One email log row with a known recipient, subject and body.</summary>
    public static async Task<Guid> SeedEmailLogEntryAsync(
        NpgsqlConnection conn, string recipient, string subject, string body, string outcome)
    {
        var id = Guid.NewGuid();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO email_log_entries
                (id, created_at_utc, source, template_key, recipient, subject, template_id, personalisation,
                 outcome, outcome_detail)
            VALUES (@id, @now, 'Module', 'Generic', @recipient, @subject, @templateId, CAST(@personalisation AS jsonb),
                    @outcome, 'Seeded by an E2E test')
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("now", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("recipient", recipient);
        cmd.Parameters.AddWithValue("subject", subject);
        cmd.Parameters.AddWithValue("templateId", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("personalisation",
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["body"] = body }));
        cmd.Parameters.AddWithValue("outcome", outcome);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    public static async Task CleanupEmailLogByRecipientDomainAsync(NpgsqlConnection conn, string domain)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM email_log_entries WHERE recipient LIKE @pattern";
        cmd.Parameters.AddWithValue("pattern", "%@" + domain);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> InsertSubscriberAsync(NpgsqlConnection conn, string email, bool suppressed)
    {
        var id = Guid.NewGuid();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO subscribers
                (id, user_sub, email_normalised, origin, confirmed_at_utc, digest_cadence, created_at_utc,
                 suppressed_at_utc, suppression_reason)
            VALUES (@id, @sub, @email, 'SignedIn', @now, 'Immediate', @now, @suppressedAt, @reason)
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("sub", $"dsi-{id:N}");
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("now", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("suppressedAt", suppressed ? DateTime.UtcNow : DBNull.Value);
        cmd.Parameters.AddWithValue("reason", suppressed ? "permanent-failure" : DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task ExecuteAsync(NpgsqlConnection conn, string sql, Guid id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
    }
}
