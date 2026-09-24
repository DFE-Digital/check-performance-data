using System.Diagnostics;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// Read-side p95 latency budget-guard for the notification statistics dashboard, on a corpus of
// roughly 250,000 recipient rows spread across 90 days — measured on the default 90-day window.
// Modelled on SearchAnalyticsLatencyTests: seed once with server-side SQL
// (fast — single round trips), warm the read once, sample 30 times, log p95 for every read and only
// enforce the 400ms budget when CPD_STRICT_PERF=1 (a shared CI runner's absolute timings are not
// stable enough to gate on; the EXPLAIN plans below are what actually get reviewed for a seq scan).
[Collection(nameof(NotificationStatsCollection))]
[Trait("Category", "Slow")]
public sealed class NotificationStatsLatencyTests
{
    private const int BudgetMs = 400;
    private const int Samples = 30;

    private readonly PostgresFixture _fixture;
    private readonly ITestOutputHelper _output;

    public NotificationStatsLatencyTests(PostgresFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task ReadSideP95Budgets_On250kRecipientCorpus_MetForEveryRead()
    {
        await SeedAsync();

        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve("90d", null, null, now);

        var reads = new (string Label, Func<NotificationStatsService, Task> Run)[]
        {
            ("Tiles", async s => await s.GetTilesAsync()),
            ("Subscription trend", async s => await s.GetSubscriptionTrendAsync(window)),
            ("Joins and leaves", async s => await s.GetJoinsAndLeavesAsync(window)),
            ("Emails sent", async s => await s.GetEmailsSentAsync(window)),
            ("Delivery outcomes", async s => await s.GetDeliveryOutcomesAsync(window)),
            ("Unsubscribe rates", async s => await s.GetUnsubscribeRatesAsync(window, 50)),
            ("Most-watched pages", async s => await s.GetMostWatchedPagesAsync(10)),
            ("Largest lists", async s => await s.GetLargestListsAsync(10)),
            ("Recent sends", async s => await s.GetRecentSendsAsync(window, 10)),
            ("Stale watched pages", async s => await s.GetStaleWatchedPagesAsync(20)),
        };

        // Warm once.
        foreach (var (_, run) in reads)
        {
            await using var ctx = _fixture.CreateContext();
            await run(new NotificationStatsService(ctx));
        }

        var p95ByLabel = new Dictionary<string, long>();
        foreach (var (label, run) in reads)
        {
            var latencies = new List<long>(Samples);
            for (var i = 0; i < Samples; i++)
            {
                await using var ctx = _fixture.CreateContext();
                var service = new NotificationStatsService(ctx);
                var sw = Stopwatch.StartNew();
                await run(service);
                sw.Stop();
                latencies.Add(sw.ElapsedMilliseconds);
            }
            p95ByLabel[label] = Percentile95(latencies);
            _output.WriteLine($"{label} p95 = {p95ByLabel[label]}ms (budget {BudgetMs}ms)");
        }

        var explain = await CaptureExplainPlansAsync(window, now);
        foreach (var (label, plan) in explain)
        {
            _output.WriteLine($"--- {label} ---");
            _output.WriteLine(plan);
        }
        // Never a path inside the repo: a temp file, same as the search-analytics precedent this
        // test is modelled on. Collected from the test run and filed as evidence separately.
        var explainPath = Path.Combine(Path.GetTempPath(), "notification-stats-explain.txt");
        await File.WriteAllTextAsync(explainPath,
            string.Join("\n\n", explain.Select(e => $"--- {e.Label} ---\n{e.Plan}")));
        _output.WriteLine($"EXPLAIN output written to {explainPath}");

        var enforceBudgets = Environment.GetEnvironmentVariable("CPD_STRICT_PERF") == "1";

        Assert.True(p95ByLabel.Count == reads.Length, "Expected a p95 sample for every read.");

        if (!enforceBudgets)
        {
            _output.WriteLine("CPD_STRICT_PERF not set — wall-clock budgets logged as advisory, not enforced.");
            return;
        }

        foreach (var (label, p95) in p95ByLabel)
        {
            Assert.True(p95 < BudgetMs, $"{label} p95 was {p95}ms, expected < {BudgetMs}ms.");
        }
    }

    private static long Percentile95(List<long> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var rank = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
        if (rank < 0) rank = 0;
        if (rank >= sorted.Length) rank = sorted.Length - 1;
        return sorted[rank];
    }

    // Single round-trips of server-side SQL: 200 pages, 6,000 signed-in subscribers, 24,000 page
    // watches, 20 lists, 12,000 memberships, 320 sends, ~250,000 recipients spread across 90 days.
    private async Task SeedAsync()
    {
        await using var ctx = _fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync("""
            TRUNCATE subscription_events, notification_send_recipients, notification_sends,
                page_subscriptions, list_subscriptions, subscriber_tokens, mailing_lists,
                subscribers, "PageNodeVersions", "PageNodes"
            RESTART IDENTITY CASCADE
            """);

        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();

        async Task Exec(string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 120;
            await cmd.ExecuteNonQueryAsync();
        }

        await Exec("""
            INSERT INTO "PageNodes" ("Id","Segment","Path","SortOrder","Title","PageType","ShowInMenu","AppearInSearch","CreatedDate","UpdatedDate")
            SELECT gen_random_uuid(), 'perf-page-'||g, 'perf-page-'||g, g, 'Perf page '||g, 'content', true, true,
                   now() - interval '10 days', now() - interval '10 days'
            FROM generate_series(1,200) g;
            """);

        await Exec("""
            INSERT INTO subscribers (id, user_sub, email_normalised, display_name, origin, confirmed_at_utc, created_at_utc, last_seen_at_utc)
            SELECT gen_random_uuid(), 'perf-sub-'||g, 'perf-sub-'||g||'@school.test', 'Perf Subscriber '||g, 'SignedIn',
                   now() - interval '200 days', now() - interval '200 days', now()
            FROM generate_series(1,6000) g;
            """);

        await Exec("""
            INSERT INTO mailing_lists (id, key, name, is_active, created_at_utc)
            SELECT gen_random_uuid(), 'perf-list-'||g, 'Perf list '||g, true, now() - interval '200 days'
            FROM generate_series(1,20) g;
            """);

        await Exec("""
            CREATE TEMP TABLE subs_tmp AS
            SELECT id, (row_number() OVER (ORDER BY id)) - 1 AS rn FROM subscribers;
            """);
        await Exec("""
            CREATE TEMP TABLE pages_tmp AS
            SELECT "Id" AS id, (row_number() OVER (ORDER BY "Id")) - 1 AS rn FROM "PageNodes";
            """);
        await Exec("""
            CREATE TEMP TABLE lists_tmp AS
            SELECT id, (row_number() OVER (ORDER BY id)) - 1 AS rn FROM mailing_lists;
            """);

        // 4 page watches per subscriber (24,000 rows), spread over the last 400 days so the
        // subscription-trend chart's 90-day and 12-month windows both have real history either
        // side of their boundary.
        await Exec("""
            INSERT INTO page_subscriptions (id, subscriber_id, page_node_id, created_at_utc)
            SELECT gen_random_uuid(), s.id, p.id, now() - (random() * 400) * interval '1 day'
            FROM subs_tmp s
            CROSS JOIN LATERAL generate_series(0,3) g
            JOIN pages_tmp p ON p.rn = (s.rn + g * 50) % 200;
            """);

        // 2 list memberships per subscriber (12,000 rows).
        await Exec("""
            INSERT INTO list_subscriptions (id, subscriber_id, mailing_list_id, created_at_utc)
            SELECT gen_random_uuid(), s.id, l.id, now() - (random() * 400) * interval '1 day'
            FROM subs_tmp s
            CROSS JOIN LATERAL generate_series(0,1) g
            JOIN lists_tmp l ON l.rn = (s.rn + g * 10) % 20;
            """);

        // ~8,000 extra historical leaves spread over the last 90 days, inserted directly (the
        // trigger only fires on a real page_subscriptions delete; this represents churn that
        // already happened before the corpus was seeded).
        await Exec("""
            INSERT INTO subscription_events (kind, target, subscriber_id, page_node_id, source, occurred_at_utc)
            SELECT 'Removed', 'Page', s.id, p.id, 'user', now() - (random() * 90) * interval '1 day'
            FROM generate_series(1, 8000) g
            JOIN subs_tmp s ON s.rn = (g * 7) % 6000
            JOIN pages_tmp p ON p.rn = (g * 13) % 200;
            """);

        // 320 sends spread over the last 90 days.
        await Exec("""
            CREATE TEMP TABLE sends_tmp AS
            WITH ins AS (
                INSERT INTO notification_sends (id, kind, page_node_id, subject, created_at_utc, created_by, recipient_count, completed_at_utc)
                SELECT gen_random_uuid(), 'PageChanged', p.id, 'Perf send '||g,
                       now() - (random() * 90) * interval '1 day', 'perf@school.test', 782,
                       now() - (random() * 89) * interval '1 day'
                FROM generate_series(1,320) g
                JOIN pages_tmp p ON p.rn = (g * 3) % 200
                RETURNING id, created_at_utc
            )
            SELECT id, (row_number() OVER (ORDER BY id)) - 1 AS rn, created_at_utc FROM ins;
            """);

        // ~250,000 recipient rows: each send reaches a contiguous window of ~782 of the 6,000
        // subscribers, offset per send so different sends overlap realistically rather than every
        // send reaching an identical audience. Status/delivery mix: 95% Sent (94% delivered / 2%
        // temporary / 1% permanent / 1% technical / 2% unresolved), 2% Failed, 2% Skipped, 1% Pending.
        await Exec("""
            INSERT INTO notification_send_recipients
                (id, notification_send_id, subscriber_id, status, delivery_status, attempts, created_at_utc, sent_at_utc)
            SELECT
                gen_random_uuid(), sd.id, s.id,
                CASE WHEN rnd.r < 0.95 THEN 'Sent'
                     WHEN rnd.r < 0.97 THEN 'Failed'
                     WHEN rnd.r < 0.99 THEN 'Skipped'
                     ELSE 'Pending' END,
                CASE WHEN rnd.r < 0.95 THEN
                    CASE WHEN rnd.dr < 0.94 THEN 'delivered'
                         WHEN rnd.dr < 0.96 THEN 'temporary-failure'
                         WHEN rnd.dr < 0.97 THEN 'permanent-failure'
                         WHEN rnd.dr < 0.98 THEN 'technical-failure'
                         ELSE NULL END
                ELSE NULL END,
                1, sd.created_at_utc,
                CASE WHEN rnd.r < 0.95 THEN sd.created_at_utc + (random() * 60) * interval '1 minute' ELSE NULL END
            FROM sends_tmp sd
            JOIN subs_tmp s ON ((s.rn + sd.rn * 19) % 6000) < 782
            CROSS JOIN LATERAL (SELECT random() AS r, random() AS dr) rnd;
            """);

        await Exec("ANALYZE subscribers, page_subscriptions, list_subscriptions, subscription_events, " +
                    "notification_sends, notification_send_recipients, \"PageNodes\";");
    }

    private async Task<IReadOnlyList<(string Label, string Plan)>> CaptureExplainPlansAsync(
        NotificationStatsWindow window, DateTime now)
    {
        var d30 = now.AddDays(-30);
        var plans = new List<(string, string)>();

        var queries = new (string Label, string Sql)[]
        {
            ("Tiles (T1-T5,T7,T8)", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT
                    (SELECT count(*) FROM (SELECT subscriber_id FROM page_subscriptions UNION SELECT subscriber_id FROM list_subscriptions) u)::int,
                    (SELECT count(*) FROM page_subscriptions)::int,
                    (SELECT count(*) FROM list_subscriptions)::int,
                    (SELECT count(*) FROM notification_sends WHERE created_at_utc >= '{d30:O}' AND created_at_utc < '{now:O}')::int,
                    (SELECT count(*) FILTER (WHERE cancelled_at_utc IS NOT NULL) FROM notification_sends WHERE created_at_utc >= '{d30:O}' AND created_at_utc < '{now:O}')::int,
                    (SELECT count(*) FROM notification_send_recipients WHERE status = 'Sent' AND sent_at_utc >= '{d30:O}' AND sent_at_utc < '{now:O}')::int,
                    (SELECT count(*) FROM subscription_events WHERE kind = 'Removed' AND source <> 'merge' AND occurred_at_utc >= '{d30:O}' AND occurred_at_utc < '{now:O}')::int;
                """),
            ("Delivery mix (windowed join)", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT r.status, r.delivery_status, count(*)
                FROM notification_send_recipients r
                JOIN notification_sends s ON s.id = r.notification_send_id
                WHERE s.created_at_utc >= '{window.FromUtc:O}' AND s.created_at_utc < '{window.ToUtc:O}' AND r.status IN ('Sent','Failed')
                GROUP BY 1, 2;
                """),
            ("Emails sent spine", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT count(*) FROM notification_send_recipients
                WHERE status = 'Sent' AND sent_at_utc >= '{window.FromUtc:O}' AND sent_at_utc < '{window.ToUtc:O}';
                """),
            ("Unsubscribe rate (per-send correlated EXISTS)", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                WITH windowed_sends AS (
                    SELECT id, created_at_utc, subject, page_node_id
                    FROM notification_sends
                    WHERE created_at_utc >= '{window.FromUtc:O}' AND created_at_utc < '{window.ToUtc:O}'
                    ORDER BY created_at_utc DESC
                    LIMIT 50
                )
                SELECT s.id, s.created_at_utc, s.subject,
                       count(*) FILTER (WHERE r.status = 'Sent')::int AS recipients,
                       count(*) FILTER (WHERE r.status = 'Sent' AND EXISTS (
                           SELECT 1 FROM subscription_events e
                           WHERE e.subscriber_id = r.subscriber_id
                             AND e.kind = 'Removed' AND e.source <> 'merge'
                             AND e.target = 'Page' AND e.page_node_id = s.page_node_id
                             AND e.occurred_at_utc >= r.sent_at_utc
                             AND e.occurred_at_utc < r.sent_at_utc + INTERVAL '72 hours'))::int AS unsubscribed
                FROM windowed_sends s
                JOIN notification_send_recipients r ON r.notification_send_id = s.id
                GROUP BY s.id, s.created_at_utc, s.subject
                ORDER BY s.created_at_utc DESC;
                """),
        };

        foreach (var (label, sql) in queries)
        {
            await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 60;
            var sb = new StringBuilder();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                sb.AppendLine(reader.GetString(0));
            }
            plans.Add((label, sb.ToString()));
        }

        return plans;
    }
}
