using System.Diagnostics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// Read-side p95 latency budget-guard for subscriber search, on a corpus of 100,000 subscribers and
// 60,000 mailing-list memberships carrying names — the bet that a plain, escaped lower()/LIKE scan
// is fast enough at this scale without a trigram extension. Modelled on NotificationStatsLatencyTests:
// seed once with server-side SQL, sample a mix of narrow and broad queries, log p95 for every one
// and only enforce the 300ms budget when CPD_STRICT_PERF=1.
[Collection(nameof(SubscriberSearchCollection))]
[Trait("Category", "Slow")]
public sealed class SubscriberSearchLatencyTests
{
    private const int BudgetMs = 300;

    private readonly PostgresFixture _fixture;
    private readonly ITestOutputHelper _output;

    public SubscriberSearchLatencyTests(PostgresFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task SearchP95_On100kSubscriberCorpus_MeetsBudget()
    {
        await SeedAsync();

        // A mix of exact address, partial address and name terms, matching the shape of query an
        // admin actually types — plus a handful of broad terms (a whole domain, a common prefix, a
        // two-character fragment) that match most or all of the corpus, which is the shape that
        // stresses the scan rather than the index-backed exact path.
        var terms = new List<string>();
        for (var i = 0; i < 5; i++) terms.Add($"perf-sub-{i * 20000}@school.test"); // exact
        for (var i = 0; i < 10; i++) terms.Add($"perf-sub-{i * 9000}"); // partial address
        for (var i = 0; i < 10; i++) terms.Add($"PerfFirst{i * 6000}"); // partial name, mixed case
        terms.Add("school.test"); // matches every subscriber's address
        terms.Add("perf-sub"); // matches every subscriber's address
        terms.Add("fi"); // two-character fragment, matches every list-membership first name
        Assert.Equal(28, terms.Count);

        // Warm once.
        await using (var warmCtx = _fixture.CreateContext())
        {
            await new SubscriberDirectory(warmCtx).SearchAsync(terms[0], 1, 20);
        }

        var latencies = new List<long>(terms.Count);
        foreach (var term in terms)
        {
            await using var ctx = _fixture.CreateContext();
            var sw = Stopwatch.StartNew();
            var page = await new SubscriberDirectory(ctx).SearchAsync(term, 1, 20);
            sw.Stop();
            latencies.Add(sw.ElapsedMilliseconds);

            // A fast empty answer is not a pass: every term is built to match something, and an
            // exact address matches exactly one subscriber.
            Assert.True(page.Total > 0, $"Search for '{term}' found nothing.");
            Assert.NotEmpty(page.Rows);
            if (term.EndsWith("@school.test", StringComparison.Ordinal))
                Assert.Equal(1, page.Total);
        }

        var p95 = Percentile95(latencies);
        _output.WriteLine($"Subscriber search p95 = {p95}ms (budget {BudgetMs}ms) over {latencies.Count} queries");
        _output.WriteLine($"All latencies (ms): {string.Join(", ", latencies)}");

        var explain = await CaptureExplainAsync(terms[5]);
        var reportPath = Path.Combine(Path.GetTempPath(), "subscriber-search-latency.txt");
        await File.WriteAllTextAsync(
            reportPath,
            $"p95 = {p95}ms (budget {BudgetMs}ms)\nAll (ms): {string.Join(", ", latencies)}\n\nEXPLAIN:\n{explain}");
        _output.WriteLine($"Report written to {reportPath}");

        var enforce = Environment.GetEnvironmentVariable("CPD_STRICT_PERF") == "1";
        if (!enforce)
        {
            _output.WriteLine("CPD_STRICT_PERF not set — p95 budget logged as advisory, not enforced.");
            return;
        }

        Assert.True(p95 < BudgetMs, $"Subscriber search p95 was {p95}ms, expected < {BudgetMs}ms.");
    }

    private static long Percentile95(List<long> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var rank = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
        if (rank < 0) rank = 0;
        if (rank >= sorted.Length) rank = sorted.Length - 1;
        return sorted[rank];
    }

    private async Task<string> CaptureExplainAsync(string term)
    {
        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            EXPLAIN (ANALYZE, BUFFERS)
            SELECT email_normalised FROM subscribers
            WHERE email_normalised ILIKE '%{term}%' ESCAPE '\'
               OR (display_name IS NOT NULL AND display_name ILIKE '%{term}%' ESCAPE '\')
            """;
        await using var reader = await cmd.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }
        return string.Join("\n", lines);
    }

    // 100,000 subscribers and 60,000 memberships (spread across 500 lists) carrying first/last
    // names, seeded with single round-trip server-side SQL — the same shape as
    // NotificationStatsLatencyTests' 250k-recipient corpus.
    private async Task SeedAsync()
    {
        await using var ctx = _fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync("""
            TRUNCATE subscription_events, notification_send_recipients, notification_sends,
                page_subscriptions, list_subscriptions, subscriber_tokens, mailing_lists,
                subscribers
            RESTART IDENTITY CASCADE
            """);

        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync();

        async Task Exec(string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 180;
            await cmd.ExecuteNonQueryAsync();
        }

        await Exec("""
            INSERT INTO subscribers
                (id, user_sub, email_normalised, display_name, origin, confirmed_at_utc, created_at_utc, last_seen_at_utc)
            SELECT gen_random_uuid(), 'perf-sub-'||g, 'perf-sub-'||g||'@school.test', 'Perf Subscriber '||g,
                   'SignedIn', now() - interval '200 days', now() - interval '200 days', now()
            FROM generate_series(0, 99999) g;
            """);

        await Exec("""
            INSERT INTO mailing_lists (id, key, name, is_active, name_collection, created_at_utc)
            SELECT gen_random_uuid(), 'perf-list-'||g, 'Perf list '||g, true, 'Optional', now() - interval '200 days'
            FROM generate_series(1, 500) g;
            """);

        await Exec("""
            CREATE TEMP TABLE subs_tmp AS
            SELECT id, (row_number() OVER (ORDER BY id)) - 1 AS rn FROM subscribers;
            """);
        await Exec("""
            CREATE TEMP TABLE lists_tmp AS
            SELECT id, (row_number() OVER (ORDER BY id)) - 1 AS rn FROM mailing_lists;
            """);

        // 60,000 memberships (3 lists each for 20,000 of the 100,000 subscribers), each carrying a
        // first/last name distinct enough to match the query terms above.
        await Exec("""
            INSERT INTO list_subscriptions (id, subscriber_id, mailing_list_id, created_at_utc, first_name, last_name)
            SELECT gen_random_uuid(), s.id, l.id, now() - (random() * 200) * interval '1 day',
                   'PerfFirst'||s.rn, 'PerfLast'||s.rn
            FROM subs_tmp s
            CROSS JOIN generate_series(0, 2) k
            JOIN lists_tmp l ON l.rn = (s.rn + k) % 500
            WHERE s.rn % 5 = 0;
            """);
    }
}
