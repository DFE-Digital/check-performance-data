using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

// Seeds one page with followers straight into Postgres, the same way NotificationSendSeedHelper
// does: the test stack has no screen that makes a follower with a known address.
public static class PageFollowerSeedHelper
{
    public sealed record Seeded(Guid PageId, string Title, IReadOnlyList<(Guid Id, string Email)> Followers);

    public static async Task<Seeded> SeedAsync(NpgsqlConnection conn, string titlePrefix, int followerCount)
    {
        var pageId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var title = $"{titlePrefix} {pageId:N}";

        await using (var cmd = conn.CreateCommand())
        {
            // Hidden from the menu and from search, so other tests running alongside do not see it.
            cmd.CommandText = """
                INSERT INTO "PageNodes"
                    ("Id","Segment","Path","SortOrder","Title","PageType","ShowInMenu","AppearInSearch","CreatedDate","UpdatedDate")
                VALUES (@id, @segment, @segment, 0, @title, 'content', false, false, @now, @now)
                """;
            cmd.Parameters.AddWithValue("id", pageId);
            cmd.Parameters.AddWithValue("segment", $"e2e-followers-{pageId:N}");
            cmd.Parameters.AddWithValue("title", title);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        var followers = new List<(Guid, string)>();
        for (var i = 0; i < followerCount; i++)
        {
            var subscriberId = Guid.NewGuid();
            var email = $"follower{i}-{subscriberId:N}@e2e-followers.test";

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
                    INSERT INTO page_subscriptions (id, subscriber_id, page_node_id, created_at_utc)
                    VALUES (@id, @subscriberId, @pageId, @now)
                    """;
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("subscriberId", subscriberId);
                cmd.Parameters.AddWithValue("pageId", pageId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync();
            }

            followers.Add((subscriberId, email));
        }

        return new Seeded(pageId, title, followers);
    }

    public static async Task CleanupAsync(NpgsqlConnection conn, Seeded seeded)
    {
        foreach (var sql in new[]
                 {
                     "DELETE FROM subscription_events WHERE subscriber_id = ANY(@ids)",
                     "DELETE FROM page_subscriptions WHERE page_node_id = @pageId",
                     "DELETE FROM subscribers WHERE id = ANY(@ids)",
                     "DELETE FROM \"PageNodes\" WHERE \"Id\" = @pageId"
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("ids", seeded.Followers.Select(f => f.Id).ToArray());
            cmd.Parameters.AddWithValue("pageId", seeded.PageId);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
