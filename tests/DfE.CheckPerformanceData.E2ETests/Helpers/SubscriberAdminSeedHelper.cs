using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

// Seeds people for the Notifications > Subscribers screens straight into Postgres. Every address
// uses the reserved e2e-subscribers.test domain, and cleanup goes by exact address, so it also
// removes the bare "kept" row an erase leaves behind, and never touches anyone else.
public static class SubscriberAdminSeedHelper
{
    public const string Domain = "e2e-subscribers.test";

    public sealed record Person(
        Guid Id, string Email, string DisplayName, string Organisation, string ListName, string FirstName,
        string LastName, string PageTitle, Guid PageId, string EmailSubject);

    /// <summary>The "rows per page" admin setting, or its default of 20 when nothing is stored.</summary>
    public static async Task<int> PageLengthAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"Value\" FROM \"Settings\" WHERE \"Key\" = 'CMS:PageLength'";
        var stored = await cmd.ExecuteScalarAsync() as string;
        return int.TryParse(stored, out var size) && size > 0 ? size : 20;
    }

    /// <summary>
    /// One confirmed person with a name on a sign-up, an organisation, one mailing list, one followed
    /// page and one sent email, so every section of their page has something in it.
    /// </summary>
    public static async Task<Person> SeedPersonAsync(NpgsqlConnection conn, string token)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var email = $"person-{token}@{Domain}";
        var displayName = $"Dana{token} Display";
        var organisation = $"Organisation {token} School";
        var listName = $"E2E subscribers list {token}";
        var firstName = $"Given{token}";
        var lastName = $"Family{token}";

        await ExecuteAsync(conn, """
            INSERT INTO subscribers
                (id, user_sub, email_normalised, display_name, origin, confirmed_at_utc, digest_cadence,
                 created_at_utc, organisation_name)
            VALUES (@id, @sub, @email, @display, 'SignedIn', @now, 'Immediate', @now, @org)
            """,
            ("id", id), ("sub", $"dsi-{id:N}"), ("email", email), ("display", displayName),
            ("now", now), ("org", organisation));

        var listId = Guid.NewGuid();
        await ExecuteAsync(conn, """
            INSERT INTO mailing_lists (id, key, name, is_active, name_collection, created_at_utc)
            VALUES (@id, @key, @name, true, 'Optional', @now)
            """,
            ("id", listId), ("key", $"e2e-subs-{token}"), ("name", listName), ("now", now));
        await ExecuteAsync(conn, """
            INSERT INTO list_subscriptions (id, subscriber_id, mailing_list_id, created_at_utc, first_name, last_name)
            VALUES (@id, @sub, @list, @now, @first, @last)
            """,
            ("id", Guid.NewGuid()), ("sub", id), ("list", listId), ("now", now), ("first", firstName), ("last", lastName));

        var page = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers page", 0);
        await ExecuteAsync(conn, """
            INSERT INTO page_subscriptions (id, subscriber_id, page_node_id, created_at_utc)
            VALUES (@id, @sub, @page, @now)
            """,
            ("id", Guid.NewGuid()), ("sub", id), ("page", page.PageId), ("now", now));

        var sendId = Guid.NewGuid();
        var subject = $"E2E subscribers email {token}";
        await ExecuteAsync(conn, """
            INSERT INTO notification_sends (id, kind, subject, created_at_utc, created_by, recipient_count)
            VALUES (@id, 'PageChanged', @subject, @now, 'e2e@school.test', 1)
            """,
            ("id", sendId), ("subject", subject), ("now", now));
        await ExecuteAsync(conn, """
            INSERT INTO notification_send_recipients
                (id, notification_send_id, subscriber_id, status, notify_message_id, attempts, created_at_utc, sent_at_utc)
            VALUES (@id, @send, @sub, 'Sent', @notify, 1, @now, @now)
            """,
            ("id", Guid.NewGuid()), ("send", sendId), ("sub", id), ("notify", $"e2e-{Guid.NewGuid():N}"), ("now", now));

        // The person page reads the email log, so the same email is logged there as well.
        await ExecuteAsync(conn, """
            INSERT INTO email_log_entries
                (id, created_at_utc, source, template_key, recipient, subject, personalisation, outcome)
            VALUES (@id, @now, 'Module', 'Generic', @recipient, @subject, CAST('{}' AS jsonb), 'Sent')
            """,
            ("id", Guid.NewGuid()), ("now", now), ("recipient", email), ("subject", subject));

        return new Person(id, email, displayName, organisation, listName, firstName, lastName, page.Title, page.PageId, subject);
    }

    /// <summary>Plain confirmed subscribers with no names, lists or follows, to fill a long list.</summary>
    public static async Task<IReadOnlyList<string>> SeedPlainAsync(NpgsqlConnection conn, string token, int count)
    {
        var emails = new List<string>();
        var now = DateTime.UtcNow;
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            var email = $"pg-{token}-{i}@{Domain}";
            emails.Add(email);
            await ExecuteAsync(conn, """
                INSERT INTO subscribers
                    (id, user_sub, email_normalised, origin, confirmed_at_utc, digest_cadence, created_at_utc)
                VALUES (@id, @sub, @email, 'SignedIn', @now, 'Immediate', @now)
                """,
                ("id", id), ("sub", $"dsi-{id:N}"), ("email", email), ("now", now));
        }

        return emails;
    }

    public static async Task<bool> ExistsAsync(NpgsqlConnection conn, string email)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM subscribers WHERE email_normalised = @email";
        cmd.Parameters.AddWithValue("email", email);
        return (long)(await cmd.ExecuteScalarAsync())! > 0;
    }

    public static async Task<bool> IsSuppressedAsync(NpgsqlConnection conn, string email)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM subscribers WHERE email_normalised = @email AND suppressed_at_utc IS NOT NULL";
        cmd.Parameters.AddWithValue("email", email);
        return (long)(await cmd.ExecuteScalarAsync())! > 0;
    }

    /// <summary>Removes everything seeded for the given addresses, including the row an erase keeps.</summary>
    public static async Task CleanupAsync(NpgsqlConnection conn, IEnumerable<string> emails, IEnumerable<Person> people)
    {
        var peopleList = people.ToList();
        var emailArray = emails.Concat(peopleList.Select(p => p.Email)).Distinct().ToArray();
        var pageIds = peopleList.Select(p => p.PageId).ToArray();
        var subjects = peopleList.Select(p => p.EmailSubject).ToArray();
        var listNames = peopleList.Select(p => p.ListName).ToArray();

        foreach (var sql in new[]
                 {
                     "DELETE FROM notification_send_recipients WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = ANY(@emails))",
                     "DELETE FROM notification_sends WHERE subject = ANY(@subjects)",
                     "DELETE FROM email_log_entries WHERE recipient = ANY(@emails)",
                     "DELETE FROM list_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = ANY(@emails))",
                     "DELETE FROM mailing_lists WHERE name = ANY(@listNames)",
                     "DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = ANY(@emails)) OR page_node_id = ANY(@pageIds)",
                     "DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = ANY(@emails))",
                     "DELETE FROM subscription_events WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = ANY(@emails))",
                     "DELETE FROM subscribers WHERE email_normalised = ANY(@emails)",
                     "DELETE FROM \"PageNodes\" WHERE \"Id\" = ANY(@pageIds)"
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("emails", emailArray);
            cmd.Parameters.AddWithValue("pageIds", pageIds);
            cmd.Parameters.AddWithValue("subjects", subjects);
            cmd.Parameters.AddWithValue("listNames", listNames);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync();
    }
}
