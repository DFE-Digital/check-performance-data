using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes the recipient rows of sends that finished before the cutoff. A waiting or in-progress
/// row is never deleted, even on a finished send, because the outbox can still take it. Each batch
/// is one statement: it deletes the rows and stamps <c>recipients_purged_at_utc</c> on their sends,
/// so a stop between batches leaves no row half deleted and no send unmarked.
/// <para>
/// It also deletes finished digest items older than the cutoff, before the recipient rows. An item is
/// finished when the summary that carries it is done (its recipient row is not Pending or Sending) or
/// when its send was cancelled, so it can never be sent. An item that still waits for a summary, or
/// whose summary row can still be sent, stays: the summary is built from its items. An item points at
/// its summary's recipient row with a cascading key, so the recipient delete below removes any item
/// left on a row it deletes; the order only keeps the two deletes from depending on that cascade.
/// </para>
/// </summary>
public sealed class SendRecipientPurgeService : ISendRecipientPurgeService
{
    private readonly IPortalDbContext _dbContext;
    private readonly int _batchSize;

    public SendRecipientPurgeService(IPortalDbContext dbContext, int batchSize = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _dbContext = dbContext;
        _batchSize = batchSize;
    }

    public async Task<int> PurgeAsync(DateTime finishedBeforeUtc, CancellationToken cancellationToken = default)
    {
        await PurgeDigestItemsAsync(finishedBeforeUtc, cancellationToken);

        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The data-changing CTEs run in full even though the outer SELECT reads only one.
            // ToListAsync, not SingleAsync: EF would wrap the statement in a sub-select, and
            // PostgreSQL allows a data-changing WITH only at the top level.
            var deleted = (await _dbContext.Database.SqlQuery<int>($"""
                WITH gone AS (
                    DELETE FROM notification_send_recipients
                    WHERE id IN (
                        SELECT r.id
                        FROM notification_send_recipients r
                        JOIN notification_sends s ON s.id = r.notification_send_id
                        WHERE s.completed_at_utc < {finishedBeforeUtc}
                          AND r.status NOT IN ('Pending', 'Sending')
                        LIMIT {_batchSize})
                    RETURNING notification_send_id),
                stamped AS (
                    UPDATE notification_sends
                    SET recipients_purged_at_utc = now()
                    WHERE id IN (SELECT notification_send_id FROM gone)
                      AND recipients_purged_at_utc IS NULL)
                SELECT count(*)::int AS "Value" FROM gone
                """).ToListAsync(cancellationToken)).Single();

            total += deleted;
            if (deleted < _batchSize) return total;
        }
    }

    private async Task PurgeDigestItemsAsync(DateTime finishedBeforeUtc, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var deleted = await _dbContext.Database.ExecuteSqlAsync($"""
                DELETE FROM notification_digest_items
                WHERE id IN (
                    SELECT i.id
                    FROM notification_digest_items i
                    LEFT JOIN notification_send_recipients r ON r.id = i.digest_recipient_id
                    JOIN notification_sends s ON s.id = i.notification_send_id
                    WHERE i.created_at_utc < {finishedBeforeUtc}
                      AND ((i.digest_recipient_id IS NOT NULL AND r.status NOT IN ('Pending', 'Sending'))
                        OR (i.digest_recipient_id IS NULL AND s.cancelled_at_utc IS NOT NULL))
                    LIMIT {_batchSize})
                """, cancellationToken);

            if (deleted < _batchSize) return;
        }
    }
}
