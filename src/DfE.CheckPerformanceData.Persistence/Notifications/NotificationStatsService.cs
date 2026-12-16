using System.Data;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Reads notification statistics for the admin dashboard. Aggregation happens database-side, with
// gap-filled generate_series spines so a window with no activity still returns a bucket for every
// period (the empty-state charts still draw axes). Every date crosses as an @-bound parameter —
// "now" comes from the injected clock, never SQL now() — so a test can drive the whole service from
// one captured instant with no ambient wall-clock read anywhere in it.
//
// The subscriber growth chart is reconstructed backwards from the live totals (CumulativeSeries):
// anchoring to present truth means the most recent point is always exact regardless of what history
// before the ledger existed looked like.
//
// Suppressed-address counts go through AddressSuppression, the one definition of "may this address
// be emailed" already used by the enqueue filter and the mailing-list admin screens — not a row's
// own SuppressedAtUtc flag, which double-counts an address held across more than one subscriber row.
public sealed class NotificationStatsService : INotificationStatsService
{
    // Internal, and read directly by NotificationStatsLatencyTests, so the EXPLAIN plan it
    // reviews is always the query this service actually runs rather than a hand-kept copy that
    // can drift the moment one changes without the other.
    internal const string UnsubscribeRatesSql = """
        WITH windowed_sends AS (
            SELECT id, created_at_utc, subject, page_node_id
            FROM notification_sends s
            WHERE created_at_utc >= @from AND created_at_utc < @to
              AND kind = 'PageChanged'
              AND EXISTS (SELECT 1 FROM notification_send_recipients r WHERE r.notification_send_id = s.id)
            ORDER BY created_at_utc DESC
            LIMIT @limit
        )
        SELECT s.id, s.created_at_utc, s.subject,
               count(*) FILTER (WHERE r.status = 'Sent')::int AS recipients,
               count(*) FILTER (WHERE r.status = 'Sent' AND EXISTS (
                   SELECT 1 FROM subscription_events e
                   WHERE e.subscriber_id = r.subscriber_id
                     AND e.kind = 'Removed' AND e.
        """ + DfE.CheckPerformanceData.Application.Notifications.SubscriptionEventSources.ExcludedFromLeavesSql + """

                     AND e.target = 'Page' AND e.page_node_id = s.page_node_id
                     AND e.occurred_at_utc >= r.sent_at_utc
                     AND e.occurred_at_utc < r.sent_at_utc + INTERVAL '72 hours'))::int AS unsubscribed,
               max(r.sent_at_utc) AS last_sent_at_utc
        FROM windowed_sends s
        JOIN notification_send_recipients r ON r.notification_send_id = s.id
        GROUP BY s.id, s.created_at_utc, s.subject
        ORDER BY s.created_at_utc DESC
        """;

    private readonly IPortalDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public NotificationStatsService(IPortalDbContext dbContext, TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ResolvedStatsWindow ResolveWindow(string? range, DateTime? from, DateTime? to)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return new ResolvedStatsWindow(NotificationStatsWindow.Resolve(range, from, to, now), now);
    }

    public async Task<NotificationStatsTiles> GetTilesAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var d30 = now.AddDays(-30);

        var subscribers = 0;
        var pageWatches = 0;
        var listMemberships = 0;
        var sendsLast30 = 0;
        var cancelledSendsLast30 = 0;
        var emailsSentLast30 = 0;
        var unsubscribesLast30 = 0;

        var tilesSql = $"""
            SELECT
                (SELECT count(*) FROM (
                    SELECT subscriber_id FROM page_subscriptions
                    UNION
                    SELECT subscriber_id FROM list_subscriptions) u)::int AS subscribers,
                (SELECT count(*) FROM page_subscriptions)::int AS page_watches,
                (SELECT count(*) FROM list_subscriptions)::int AS list_memberships,
                (SELECT count(*) FROM notification_sends
                    WHERE created_at_utc >= @from AND created_at_utc < @to)::int AS sends_last_30,
                (SELECT count(*) FILTER (WHERE cancelled_at_utc IS NOT NULL) FROM notification_sends
                    WHERE created_at_utc >= @from AND created_at_utc < @to)::int AS cancelled_sends_last_30,
                (SELECT count(*) FROM notification_send_recipients
                    WHERE status = 'Sent' AND sent_at_utc >= @from AND sent_at_utc < @to)::int AS emails_sent_last_30,
                (SELECT count(*) FROM subscription_events
                    WHERE kind = 'Removed' AND {SubscriptionEventSources.ExcludedFromLeavesSql}
                      AND occurred_at_utc >= @from AND occurred_at_utc < @to)::int AS unsubscribes_last_30
            """;

        await ReadAsync(tilesSql, ct, command =>
        {
            AddDate(command, "from", d30);
            AddDate(command, "to", now);
        }, reader =>
        {
            subscribers = reader.GetInt32(0);
            pageWatches = reader.GetInt32(1);
            listMemberships = reader.GetInt32(2);
            sendsLast30 = reader.GetInt32(3);
            cancelledSendsLast30 = reader.GetInt32(4);
            emailsSentLast30 = reader.GetInt32(5);
            unsubscribesLast30 = reader.GetInt32(6);
        });

        var delivery = await ReadDeliveryBreakdownAsync(d30, now, ct);

        // Address-level, matching the enqueue filter and the mailing-list admin screens: an address
        // held across more than one subscriber row must not be counted twice.
        var suppressed = await AddressSuppression.SuppressedEmails(_dbContext).CountAsync(ct);

        return new NotificationStatsTiles(
            subscribers, pageWatches, listMemberships, sendsLast30, cancelledSendsLast30,
            emailsSentLast30, delivery, suppressed, unsubscribesLast30);
    }

    public async Task<IReadOnlyList<SubscriptionTrendPoint>> GetSubscriptionTrendAsync(
        NotificationStatsWindow window, CancellationToken ct = default)
    {
        var (bucketExprFmt, intervalLiteral) = BucketSqlPieces(window.BucketSize);
        var spineStart = string.Format(bucketExprFmt, "@from");
        var spineEnd = string.Format(bucketExprFmt, "@to");
        var groupedBucketExpr = string.Format(bucketExprFmt, "occurred_at_utc");

        var netSql = $"""
            SELECT b.bucket,
                   COALESCE(e.page_net, 0)::int AS page_net,
                   COALESCE(e.list_net, 0)::int AS list_net
            FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
            LEFT JOIN (
                SELECT {groupedBucketExpr} AS bucket,
                       SUM(CASE WHEN target = 'Page' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END ELSE 0 END) AS page_net,
                       SUM(CASE WHEN target = 'List' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END ELSE 0 END) AS list_net
                FROM subscription_events
                WHERE occurred_at_utc >= @from AND occurred_at_utc < @to
                GROUP BY 1
            ) e ON e.bucket = b.bucket
            WHERE b.bucket < (@to AT TIME ZONE 'UTC')
            ORDER BY b.bucket
            """;

        var bucketStarts = new List<DateTime>();
        var pageNets = new List<int>();
        var listNets = new List<int>();

        await ReadAsync(netSql, ct, c => BindWindow(c, window), reader =>
        {
            bucketStarts.Add(AsUtc(reader.GetDateTime(0)));
            pageNets.Add(reader.GetInt32(1));
            listNets.Add(reader.GetInt32(2));
        });

        if (bucketStarts.Count == 0) return [];

        var tailSql = """
            SELECT (SELECT count(*) FROM page_subscriptions)::int AS page_now,
                   (SELECT count(*) FROM list_subscriptions)::int AS list_now,
                   COALESCE(SUM(CASE WHEN target = 'Page' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END END), 0)::int AS page_after,
                   COALESCE(SUM(CASE WHEN target = 'List' THEN CASE kind WHEN 'Added' THEN 1 ELSE -1 END END), 0)::int AS list_after
            FROM subscription_events WHERE occurred_at_utc >= @to
            """;

        var pageNow = 0;
        var listNow = 0;
        var pageAfter = 0;
        var listAfter = 0;

        await ReadAsync(tailSql, ct, c => AddDate(c, "to", window.ToUtc), reader =>
        {
            pageNow = reader.GetInt32(0);
            listNow = reader.GetInt32(1);
            pageAfter = reader.GetInt32(2);
            listAfter = reader.GetInt32(3);
        });

        var pageLevels = CumulativeSeries.Reconstruct(pageNow, pageAfter, pageNets);
        var listLevels = CumulativeSeries.Reconstruct(listNow, listAfter, listNets);

        return bucketStarts
            .Select((bucket, i) => new SubscriptionTrendPoint(bucket, pageLevels[i], listLevels[i]))
            .ToList();
    }

    public async Task<IReadOnlyList<JoinsLeavesPoint>> GetJoinsAndLeavesAsync(
        NotificationStatsWindow window, CancellationToken ct = default)
    {
        var (bucketExprFmt, intervalLiteral) = BucketSqlPieces(window.BucketSize);
        var spineStart = string.Format(bucketExprFmt, "@from");
        var spineEnd = string.Format(bucketExprFmt, "@to");
        var groupedBucketExpr = string.Format(bucketExprFmt, "occurred_at_utc");

        var sql = $"""
            SELECT b.bucket,
                   COALESCE(e.joins, 0)::int AS joins,
                   COALESCE(e.leaves, 0)::int AS leaves
            FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
            LEFT JOIN (
                SELECT {groupedBucketExpr} AS bucket,
                       count(*) FILTER (WHERE kind = 'Added') AS joins,
                       count(*) FILTER (WHERE kind = 'Removed') AS leaves
                FROM subscription_events
                WHERE occurred_at_utc >= @from AND occurred_at_utc < @to AND {SubscriptionEventSources.ExcludedFromLeavesSql}
                GROUP BY 1
            ) e ON e.bucket = b.bucket
            WHERE b.bucket < (@to AT TIME ZONE 'UTC')
            ORDER BY b.bucket
            """;

        var points = new List<JoinsLeavesPoint>();
        await ReadAsync(sql, ct, c => BindWindow(c, window), reader =>
        {
            points.Add(new JoinsLeavesPoint(AsUtc(reader.GetDateTime(0)), reader.GetInt32(1), reader.GetInt32(2)));
        });
        return points;
    }

    public async Task<IReadOnlyList<VolumeBucket>> GetEmailsSentAsync(
        NotificationStatsWindow window, CancellationToken ct = default)
    {
        var (bucketExprFmt, intervalLiteral) = BucketSqlPieces(window.BucketSize);
        var spineStart = string.Format(bucketExprFmt, "@from");
        var spineEnd = string.Format(bucketExprFmt, "@to");
        var groupedBucketExpr = string.Format(bucketExprFmt, "sent_at_utc");

        var sql = $"""
            SELECT b.bucket, COALESCE(e.value, 0)::int AS value
            FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
            LEFT JOIN (
                SELECT {groupedBucketExpr} AS bucket, count(*)::int AS value
                FROM notification_send_recipients
                WHERE status = 'Sent' AND sent_at_utc >= @from AND sent_at_utc < @to
                GROUP BY 1
            ) e ON e.bucket = b.bucket
            WHERE b.bucket < (@to AT TIME ZONE 'UTC')
            ORDER BY b.bucket
            """;

        var buckets = new List<VolumeBucket>();
        await ReadAsync(sql, ct, c => BindWindow(c, window), reader =>
        {
            buckets.Add(new VolumeBucket(AsUtc(reader.GetDateTime(0)), reader.GetInt32(1), 0));
        });
        return buckets;
    }

    public async Task<IReadOnlyList<DeliveryOutcomePoint>> GetDeliveryOutcomesAsync(
        NotificationStatsWindow window, CancellationToken ct = default)
    {
        // The spine is generated once here (bucketed on send creation, same rule as everywhere
        // else) so every bucket in the window appears even when nothing landed in it; the raw
        // grouped rows are then folded onto it and classified in C#, over a handful of rows.
        var (bucketExprFmt, intervalLiteral) = BucketSqlPieces(window.BucketSize);
        var spineStart = string.Format(bucketExprFmt, "@from");
        var spineEnd = string.Format(bucketExprFmt, "@to");
        var groupedBucketExpr = string.Format(bucketExprFmt, "s.created_at_utc");

        var spineSql = $"""
            SELECT b.bucket FROM generate_series({spineStart}, {spineEnd}, {intervalLiteral}) AS b(bucket)
            WHERE b.bucket < (@to AT TIME ZONE 'UTC')
            ORDER BY b.bucket
            """;

        var bucketStarts = new List<DateTime>();
        await ReadAsync(spineSql, ct, c => BindWindow(c, window), reader =>
        {
            bucketStarts.Add(AsUtc(reader.GetDateTime(0)));
        });

        var groupedSql = $"""
            SELECT {groupedBucketExpr} AS bucket, r.status, r.delivery_status, count(*)::int AS c
            FROM notification_send_recipients r
            JOIN notification_sends s ON s.id = r.notification_send_id
            WHERE s.created_at_utc >= @from AND s.created_at_utc < @to AND r.status IN ('Sent', 'Failed')
            GROUP BY 1, 2, 3
            """;

        var byBucket = new Dictionary<DateTime, Dictionary<DeliveryOutcome, int>>();
        await ReadAsync(groupedSql, ct, c => BindWindow(c, window), reader =>
        {
            var bucket = AsUtc(reader.GetDateTime(0));
            var status = reader.GetString(1);
            var deliveryStatus = reader.IsDBNull(2) ? null : reader.GetString(2);
            var count = reader.GetInt32(3);
            var outcome = DeliveryOutcomes.Classify(status, deliveryStatus);

            if (!byBucket.TryGetValue(bucket, out var counts))
            {
                counts = new Dictionary<DeliveryOutcome, int>();
                byBucket[bucket] = counts;
            }
            counts[outcome] = counts.GetValueOrDefault(outcome) + count;
        });

        return bucketStarts
            .Select(bucket => new DeliveryOutcomePoint(
                bucket, byBucket.TryGetValue(bucket, out var counts)
                    ? counts
                    : new Dictionary<DeliveryOutcome, int>()))
            .ToList();
    }

    public async Task<IReadOnlyList<SendUnsubscribeRate>> GetUnsubscribeRatesAsync(
        NotificationStatsWindow window, int limit, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Only page announcements (kind PageChanged) are measured: the rate is about leaving a
        // followed page, and a list welcome or a summary has no page to leave. They are filtered
        // before the limit, so newer sends of another kind cannot push them out.
        //
        // The `limit` most recent sends are chosen first, in their own cheap indexed scan, before
        // ever touching notification_send_recipients — a window can hold far more sends than
        // `limit`, and running the per-recipient correlated EXISTS below against every one of them
        // (rather than only the sends actually returned) is what made this read miss its budget on
        // a quarter-million-row corpus.
        var rows = new List<SendUnsubscribeRate>();
        await ReadAsync(UnsubscribeRatesSql, ct, c =>
        {
            BindWindow(c, window);
            c.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        }, reader =>
        {
            var createdAt = AsUtc(reader.GetDateTime(1));
            // The 72-hour attribution window for a send's own recipients runs from when each was
            // actually sent, not from when the send row was created — a slow drain can still be
            // inside that window long after an old send was created.
            var lastSentAt = reader.IsDBNull(5) ? createdAt : AsUtc(reader.GetDateTime(5));
            rows.Add(new SendUnsubscribeRate(
                reader.GetGuid(0), createdAt, reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4),
                WindowOpen: lastSentAt > now.AddHours(-72)));
        });

        rows.Reverse();
        return rows;
    }

    public async Task<IReadOnlyList<WatchedPageRow>> GetMostWatchedPagesAsync(
        int limit, CancellationToken ct = default)
    {
        var counts = await _dbContext.PageSubscriptions
            .GroupBy(p => p.PageNodeId)
            .Select(g => new { PageNodeId = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.PageNodeId)
            .Take(limit)
            .ToListAsync(ct);

        if (counts.Count == 0) return [];

        var ids = counts.Select(c => c.PageNodeId).ToList();
        var nodes = await _dbContext.PageNodes
            .IgnoreQueryFilters()
            .Where(n => ids.Contains(n.Id))
            .Select(n => new { n.Id, n.Title, n.Path, n.DeletedDate })
            .ToListAsync(ct);

        return counts
            .Join(nodes, c => c.PageNodeId, n => n.Id,
                (c, n) => new WatchedPageRow(n.Id, n.Title, n.Path, n.DeletedDate != null, c.Count))
            .ToList();
    }

    public async Task<IReadOnlyList<ListSizeRow>> GetLargestListsAsync(int limit, CancellationToken ct = default)
    {
        var d30 = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-30);

        return await _dbContext.MailingLists
            .Select(l => new
            {
                l.Id,
                l.Key,
                l.Name,
                l.IsActive,
                Members = l.Subscriptions.Count(),
                Recent = l.Subscriptions.Count(s => s.CreatedAtUtc >= d30)
            })
            .OrderByDescending(x => x.Members)
            .ThenBy(x => x.Name)
            .Take(limit)
            .Select(x => new ListSizeRow(x.Id, x.Key, x.Name, x.IsActive, x.Members, x.Recent))
            .ToListAsync(ct);
    }

    // The recipient purge deletes a send's per-recipient rows and stamps recipients_purged_at_utc
    // on the send (SendRecipientPurgeService). The charts built from those rows then read zero for
    // that send's period, which is "no longer held", not "nothing happened".
    public async Task<DateTime?> GetRecipientDataPurgedBeforeAsync(
        NotificationStatsWindow window, CancellationToken ct = default) =>
        await _dbContext.NotificationSends
            .Where(s => s.RecipientsPurgedAtUtc != null
                && s.CreatedAtUtc >= window.FromUtc && s.CreatedAtUtc < window.ToUtc)
            .MaxAsync(s => (DateTime?)s.CreatedAtUtc, ct);

    public async Task<IReadOnlyList<RecentSendRow>> GetRecentSendsAsync(
        NotificationStatsWindow window, int limit, CancellationToken ct = default)
    {
        const string sendsSql = """
            SELECT s.id, s.created_at_utc, s.subject, s.page_node_id, s.created_by,
                   s.recipient_count, s.cancelled_at_utc, s.completed_at_utc, s.kind,
                   s.recipients_purged_at_utc IS NOT NULL
            FROM notification_sends s
            WHERE s.created_at_utc >= @from AND s.created_at_utc < @to
            ORDER BY s.created_at_utc DESC
            LIMIT @limit
            """;

        var sends = new List<(Guid Id, DateTime CreatedAtUtc, string Subject, Guid? PageNodeId,
            string? CreatedBy, int RecipientCount, bool Cancelled, bool Completed, string Kind,
            bool RecipientsPurged)>();

        await ReadAsync(sendsSql, ct, c =>
        {
            BindWindow(c, window);
            c.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        }, reader =>
        {
            sends.Add((
                reader.GetGuid(0), AsUtc(reader.GetDateTime(1)), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5), !reader.IsDBNull(6), !reader.IsDBNull(7), reader.GetString(8),
                reader.GetBoolean(9)));
        });

        if (sends.Count == 0) return [];

        var sendIds = sends.Select(s => s.Id).ToList();
        var breakdownByStatus = await _dbContext.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId))
            .GroupBy(r => new { r.NotificationSendId, r.Status, r.DeliveryStatus, r.SkipReason })
            .Select(g => new
            {
                g.Key.NotificationSendId, g.Key.Status, g.Key.DeliveryStatus, g.Key.SkipReason, Count = g.Count()
            })
            .ToListAsync(ct);
        var heldWaitingBySend = await HeldChangesWaiting.CountBySendAsync(_dbContext, sendIds, ct);

        var pageIds = sends.Where(s => s.PageNodeId is not null).Select(s => s.PageNodeId!.Value).ToList();
        var pageTitles = await _dbContext.PageNodes
            .IgnoreQueryFilters()
            .Where(n => pageIds.Contains(n.Id))
            .Select(n => new { n.Id, n.Title })
            .ToDictionaryAsync(n => n.Id, n => n.Title, ct);

        var result = new List<RecentSendRow>();
        foreach (var send in sends)
        {
            var rows = breakdownByStatus.Where(r => r.NotificationSendId == send.Id).ToList();
            var delivered = 0;
            var failed = 0;
            var unknown = 0;
            var pending = 0;
            var inFlight = 0;
            var skipped = 0;
            var held = 0;

            foreach (var row in rows)
            {
                if (row.Status == "Pending") { pending += row.Count; continue; }
                if (row.Status == "Sending") { inFlight += row.Count; continue; }
                // A duplicate-address row was never going to be sent — it's not part of the
                // recipient total (NotificationOutbox never counted it there either) and the send
                // history excludes it from both "processed" and "skipped" for the same reason, so
                // the stats page has to agree rather than showing "not sent" for an address the
                // send never intended to reach separately.
                if (row.Status == "Skipped" && row.SkipReason == "DuplicateAddress") continue;
                if (row.Status == "Skipped" && row.SkipReason == Application.Notifications.NotificationRecipientStates.HeldForDigest) { held += row.Count; continue; }
                if (row.Status == "Skipped") { skipped += row.Count; continue; }
                if (row.Status is not ("Sent" or "Failed")) continue;

                var outcome = DeliveryOutcomes.Classify(row.Status, row.DeliveryStatus);
                if (outcome == DeliveryOutcome.Delivered) delivered += row.Count;
                else if (DeliveryOutcomes.IsFailure(outcome)) failed += row.Count;
                else unknown += row.Count;
            }

            var triggeredBy = send.CreatedBy is { } createdBy && createdBy.Contains('@')
                ? Application.Notifications.RecipientMask.Mask(createdBy)
                : send.CreatedBy;

            result.Add(new RecentSendRow(
                send.Id, send.CreatedAtUtc, send.Subject, send.PageNodeId,
                send.PageNodeId is { } pid && pageTitles.TryGetValue(pid, out var title) ? title : null,
                triggeredBy, send.RecipientCount, new DeliveryBreakdown(delivered, failed, unknown),
                pending, inFlight, skipped, send.Cancelled, send.Completed, send.Kind, held,
                heldWaitingBySend.GetValueOrDefault(send.Id), send.RecipientsPurged));
        }

        return result;
    }

    public async Task<IReadOnlyList<StaleWatchedPageRow>> GetStaleWatchedPagesAsync(
        int limit, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        const string sql = """
            SELECT n."Id", n."Title", n."Path", n."DeletedDate", w.watchers, lp.last_published
            FROM (SELECT page_node_id, count(*)::int AS watchers FROM page_subscriptions GROUP BY 1) w
            JOIN "PageNodes" n ON n."Id" = w.page_node_id
            LEFT JOIN LATERAL (
                SELECT max(v."PublishFrom") AS last_published
                FROM "PageNodeVersions" v
                WHERE v."PageNodeId" = n."Id" AND v."PublishFrom" <= @now) lp ON true
            WHERE n."DeletedDate" IS NOT NULL
               OR lp.last_published IS NULL
               OR lp.last_published < @now - INTERVAL '180 days'
            ORDER BY w.watchers DESC, n."Path"
            LIMIT @limit
            """;

        var rows = new List<StaleWatchedPageRow>();
        await ReadAsync(sql, ct, c =>
        {
            AddDate(c, "now", now);
            c.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        }, reader =>
        {
            rows.Add(new StaleWatchedPageRow(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), !reader.IsDBNull(3),
                reader.GetInt32(4), reader.IsDBNull(5) ? null : AsUtc(reader.GetDateTime(5))));
        });
        return rows;
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private async Task<DeliveryBreakdown> ReadDeliveryBreakdownAsync(
        DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        const string sql = """
            SELECT r.status, r.delivery_status, count(*)::int
            FROM notification_send_recipients r
            JOIN notification_sends s ON s.id = r.notification_send_id
            WHERE s.created_at_utc >= @from AND s.created_at_utc < @to AND r.status IN ('Sent', 'Failed')
            GROUP BY 1, 2
            """;

        var counts = new List<(DeliveryOutcome, int)>();
        await ReadAsync(sql, ct, c =>
        {
            AddDate(c, "from", fromUtc);
            AddDate(c, "to", toUtc);
        }, reader =>
        {
            var status = reader.GetString(0);
            var deliveryStatus = reader.IsDBNull(1) ? null : reader.GetString(1);
            counts.Add((DeliveryOutcomes.Classify(status, deliveryStatus), reader.GetInt32(2)));
        });

        return DeliveryBreakdown.From(counts);
    }

    private static void BindWindow(NpgsqlCommand command, NotificationStatsWindow window)
    {
        AddDate(command, "from", window.FromUtc);
        AddDate(command, "to", window.ToUtc);
    }

    private static void AddDate(NpgsqlCommand command, string name, DateTime value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    // Maps a bucket size to the pair of SQL fragments the spine queries build around. The bucket
    // expression stays in the naive "timestamp" domain (AT TIME ZONE 'UTC' once, never converted
    // back to timestamptz) so generate_series steps it with plain calendar arithmetic. Converting
    // back to timestamptz would still align each individual bucket to a UTC boundary, but
    // generate_series adds the interval to the *previous row's timestamptz value*, and Postgres
    // resolves that addition through the session's TimeZone — so a 1-month step taken across a
    // daylight-saving change would land an hour off true UTC month starts whenever the session
    // TimeZone is not UTC. Every spine bound and grouped key below is built with this same
    // fragment, so the two always compare equal regardless of session TimeZone.
    private static (string BucketExprFormat, string IntervalLiteral) BucketSqlPieces(VolumeBucketSize bucketSize) =>
        bucketSize switch
        {
            VolumeBucketSize.Day => ("date_trunc('day', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 day'"),
            VolumeBucketSize.Week => ("date_trunc('week', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 week'"),
            VolumeBucketSize.Month => ("date_trunc('month', {0} AT TIME ZONE 'UTC')", "INTERVAL '1 month'"),
            _ => throw new ArgumentOutOfRangeException(nameof(bucketSize), bucketSize, "Not used by notification statistics.")
        };

    private async Task ReadAsync(
        string sql,
        CancellationToken cancellationToken,
        Action<NpgsqlCommand> bindParameters,
        Action<NpgsqlDataReader> readRow)
    {
        var connection = (NpgsqlConnection)_dbContext.Database.GetDbConnection();
        var opened = false;
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
            opened = true;
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            bindParameters(command);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                readRow(reader);
            }
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }
}
