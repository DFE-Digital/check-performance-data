using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSubstitute;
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

    // The whole page runs every read above one after another rather than concurrently, so its own
    // budget is closer to their sum than to any one of them — a controller-level budget equal to a
    // single read's would fail on the composition alone, not on a regression.
    private const int IndexPageBudgetMs = 1_000;
    private const string IndexPageLabel = "Whole page (Index)";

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

        var reads = new (string Label, Func<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext, Task> Run)[]
        {
            ("Tiles", async ctx => await new NotificationStatsService(ctx).GetTilesAsync()),
            ("Subscription trend", async ctx => await new NotificationStatsService(ctx).GetSubscriptionTrendAsync(window)),
            ("Joins and leaves", async ctx => await new NotificationStatsService(ctx).GetJoinsAndLeavesAsync(window)),
            ("Emails sent", async ctx => await new NotificationStatsService(ctx).GetEmailsSentAsync(window)),
            ("Delivery outcomes", async ctx => await new NotificationStatsService(ctx).GetDeliveryOutcomesAsync(window)),
            ("Unsubscribe rates", async ctx => await new NotificationStatsService(ctx).GetUnsubscribeRatesAsync(window, 50)),
            ("Most-watched pages", async ctx => await new NotificationStatsService(ctx).GetMostWatchedPagesAsync(10)),
            ("Largest lists", async ctx => await new NotificationStatsService(ctx).GetLargestListsAsync(10)),
            ("Recent sends", async ctx => await new NotificationStatsService(ctx).GetRecentSendsAsync(window, 10)),
            ("Stale watched pages", async ctx => await new NotificationStatsService(ctx).GetStaleWatchedPagesAsync(20)),
            // The health scan and the full page assemble every read above into one report / one
            // response, so their own budget is what an admin actually waits on — a query-by-query
            // pass under budget does not by itself prove the page is fast.
            ("Health report", async ctx => await new NotificationHealthService(ctx).GetReportAsync()),
            (IndexPageLabel, async ctx => await RunIndexAsync(ctx, window)),
        };

        // Warm once.
        foreach (var (_, run) in reads)
        {
            await using var ctx = _fixture.CreateContext();
            await run(ctx);
        }

        var p95ByLabel = new Dictionary<string, long>();
        foreach (var (label, run) in reads)
        {
            var latencies = new List<long>(Samples);
            for (var i = 0; i < Samples; i++)
            {
                await using var ctx = _fixture.CreateContext();
                var sw = Stopwatch.StartNew();
                await run(ctx);
                sw.Stop();
                latencies.Add(sw.ElapsedMilliseconds);
            }
            p95ByLabel[label] = Percentile95(latencies);
            _output.WriteLine($"{label} p95 = {p95ByLabel[label]}ms (budget {BudgetFor(label)}ms)");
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
            var budget = BudgetFor(label);
            Assert.True(p95 < budget, $"{label} p95 was {p95}ms, expected < {budget}ms.");
        }
    }

    private static int BudgetFor(string label) => label == IndexPageLabel ? IndexPageBudgetMs : BudgetMs;

    // Times the same request path a browser hits: the controller action, with the admin's own
    // access grants resolved and the rules list built, not just the statistics reads it happens
    // to call. No rules are seeded for this corpus, so the rules and template services are never
    // actually invoked — their only job here is to satisfy the constructor.
    private static async Task RunIndexAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, NotificationStatsWindow window)
    {
        var access = Substitute.For<IAdminAccessPolicy>();
        access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.NoKey, KeySource: ValueSource.None, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Simulate));
        var rules = new NotificationRuleService(ctx, Substitute.For<IEmailTemplateService>());
        var controller = new NotificationStatsController(
            new NotificationStatsService(ctx), new NotificationHealthService(ctx), rules, access, runtime)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
            }
        };

        _ = await controller.Index(window.RangeKey, null, null, CancellationToken.None);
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

    // Mirrors NotificationStatsService.BucketSqlPieces exactly, so every EXPLAIN below runs the
    // same bucket expression the service itself would build for this window's bucket size —
    // hand-copied here for the same reason the rest of this file's queries are (see the class
    // comment): the service's job is to run its SQL, the test's is to record the plan it produces.
    private static (string ExprFormat, string IntervalLiteral) BucketSqlPieces(VolumeBucketSize bucketSize) =>
        bucketSize switch
        {
            VolumeBucketSize.Day => ("date_trunc('day', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 day'"),
            VolumeBucketSize.Week => ("date_trunc('week', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 week'"),
            VolumeBucketSize.Month => ("date_trunc('month', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 month'"),
            _ => throw new ArgumentOutOfRangeException(nameof(bucketSize))
        };

    private async Task<IReadOnlyList<(string Label, string Plan)>> CaptureExplainPlansAsync(
        NotificationStatsWindow window, DateTime now)
    {
        var d30 = now.AddDays(-30);
        var plans = new List<(string, string)>();

        var (bucketExprFmt, intervalLiteral) = BucketSqlPieces(window.BucketSize);
        var spineStart = string.Format(bucketExprFmt, $"'{window.FromUtc:O}'::timestamptz");
        var spineEnd = string.Format(bucketExprFmt, $"'{window.ToUtc:O}'::timestamptz");
        var spineBound = $"('{window.ToUtc:O}'::timestamptz AT TIME ZONE 'UTC')";

        var queries = new (string Label, string Sql)[]
        {
            ("Tiles", $"""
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
                SELECT b.bucket, COALESCE(e.value, 0)::int AS value
                FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
                LEFT JOIN (
                    SELECT {string.Format(bucketExprFmt, "sent_at_utc")} AS bucket, count(*)::int AS value
                    FROM notification_send_recipients
                    WHERE status = 'Sent' AND sent_at_utc >= '{window.FromUtc:O}' AND sent_at_utc < '{window.ToUtc:O}'
                    GROUP BY 1
                ) e ON e.bucket = b.bucket
                WHERE b.bucket < {spineBound}
                ORDER BY b.bucket;
                """),
            ("Subscription trend, net-by-bucket", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT b.bucket,
                       COALESCE(e.page_net, 0)::int AS page_net,
                       COALESCE(e.list_net, 0)::int AS list_net
                FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
                LEFT JOIN (
                    SELECT {string.Format(bucketExprFmt, "occurred_at_utc")} AS bucket,
                           SUM(CASE WHEN target = 'Page' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END ELSE 0 END) AS page_net,
                           SUM(CASE WHEN target = 'List' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END ELSE 0 END) AS list_net
                    FROM subscription_events
                    WHERE occurred_at_utc >= '{window.FromUtc:O}' AND occurred_at_utc < '{window.ToUtc:O}'
                    GROUP BY 1
                ) e ON e.bucket = b.bucket
                WHERE b.bucket < {spineBound}
                ORDER BY b.bucket;
                """),
            ("Subscription trend, tail since the window end", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT (SELECT count(*) FROM page_subscriptions)::int AS page_now,
                       (SELECT count(*) FROM list_subscriptions)::int AS list_now,
                       COALESCE(SUM(CASE WHEN target = 'Page' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END END), 0)::int AS page_after,
                       COALESCE(SUM(CASE WHEN target = 'List' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END END), 0)::int AS list_after
                FROM subscription_events WHERE occurred_at_utc >= '{window.ToUtc:O}';
                """),
            ("Joins and leaves", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT b.bucket,
                       COALESCE(e.joins, 0)::int AS joins,
                       COALESCE(e.leaves, 0)::int AS leaves
                FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
                LEFT JOIN (
                    SELECT {string.Format(bucketExprFmt, "occurred_at_utc")} AS bucket,
                           count(*) FILTER (WHERE kind = 'Added') AS joins,
                           count(*) FILTER (WHERE kind = 'Removed') AS leaves
                    FROM subscription_events
                    WHERE occurred_at_utc >= '{window.FromUtc:O}' AND occurred_at_utc < '{window.ToUtc:O}' AND source <> 'merge'
                    GROUP BY 1
                ) e ON e.bucket = b.bucket
                WHERE b.bucket < {spineBound}
                ORDER BY b.bucket;
                """),
            ("Delivery outcomes, bucketed", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT {string.Format(bucketExprFmt, "s.created_at_utc")} AS bucket, r.status, r.delivery_status, count(*)::int AS c
                FROM notification_send_recipients r
                JOIN notification_sends s ON s.id = r.notification_send_id
                WHERE s.created_at_utc >= '{window.FromUtc:O}' AND s.created_at_utc < '{window.ToUtc:O}' AND r.status IN ('Sent', 'Failed')
                GROUP BY 1, 2, 3;
                """),
            ("Recent sends", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT s.id, s.created_at_utc, s.subject, s.page_node_id, s.created_by,
                       s.recipient_count, s.cancelled_at_utc, s.completed_at_utc
                FROM notification_sends s
                WHERE s.created_at_utc >= '{window.FromUtc:O}' AND s.created_at_utc < '{window.ToUtc:O}'
                ORDER BY s.created_at_utc DESC
                LIMIT 10;
                """),
            ("Stale watched pages", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                SELECT n."Id", n."Title", n."Path", n."DeletedDate", w.watchers, lp.last_published
                FROM (SELECT page_node_id, count(*)::int AS watchers FROM page_subscriptions GROUP BY 1) w
                JOIN "PageNodes" n ON n."Id" = w.page_node_id
                LEFT JOIN LATERAL (
                    SELECT max(v."PublishFrom") AS last_published
                    FROM "PageNodeVersions" v
                    WHERE v."PageNodeId" = n."Id" AND v."PublishFrom" <= '{now:O}') lp ON true
                WHERE n."DeletedDate" IS NOT NULL
                   OR lp.last_published IS NULL
                   OR lp.last_published < '{now:O}'::timestamptz - INTERVAL '180 days'
                ORDER BY w.watchers DESC, n."Path"
                LIMIT 20;
                """),
            // Kept as a literal copy of NotificationStatsService.GetUnsubscribeRatesAsync's own SQL
            // rather than a shared constant, because this file's harness runs every plan through a
            // plain, unparameterised NpgsqlCommand — a shared string still has to be checked against
            // the service by eye whenever either one changes.
            ("Unsubscribe rate (per-send correlated EXISTS)", $"""
                EXPLAIN (ANALYZE, BUFFERS)
                WITH windowed_sends AS (
                    SELECT id, created_at_utc, subject, page_node_id
                    FROM notification_sends s
                    WHERE created_at_utc >= '{window.FromUtc:O}' AND created_at_utc < '{window.ToUtc:O}'
                      AND EXISTS (SELECT 1 FROM notification_send_recipients r WHERE r.notification_send_id = s.id)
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
                             AND e.occurred_at_utc < r.sent_at_utc + INTERVAL '72 hours'))::int AS unsubscribed,
                       max(r.sent_at_utc) AS last_sent_at_utc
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
