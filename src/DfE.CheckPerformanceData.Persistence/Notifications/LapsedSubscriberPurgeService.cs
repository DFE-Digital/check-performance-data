using System.Linq.Expressions;
using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes the subscriber rows of people who get no email updates any more (see
/// <see cref="ILapsedSubscriberPurgeService"/>). Each batch is one transaction and follows the
/// module's lock order (see NotificationOutbox): recipient rows first, then subscriber rows, both
/// ORDER BY id. Under those locks it asks the whole question again, so a person who subscribed or
/// signed in since the first read keeps their row.
///
/// What it keeps, as the erasure does: send recipient rows and subscription ledger rows stay, with
/// the subscriber link (and the recipient row's last error) cleared, so send history and the
/// statistics do not change. Tokens go with the row (cascade). The email log has its own retention.
/// No list or page membership is deleted, so the ledger triggers do not fire.
/// </summary>
public sealed class LapsedSubscriberPurgeService : ILapsedSubscriberPurgeService
{
    private readonly IPortalDbContext _dbContext;
    private readonly int _batchSize;
    private readonly TimeProvider _clock;

    public LapsedSubscriberPurgeService(
        IPortalDbContext dbContext, int batchSize = 500, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _dbContext = dbContext;
        _batchSize = batchSize;
    }

    // Every query over this runs with IgnoreQueryFilters: a membership of a deleted list is still
    // held data (as the erasure counts it), and keeps the row. With the list filter on, the person
    // would look lapsed, and the delete's cascade would fire the ledger trigger for that membership.
    private Expression<Func<Subscriber, bool>> Lapsed(DateTime cutoffUtc) =>
        s => s.SuppressedAtUtc == null
            && !(s.UserSub == null && s.ConfirmedAtUtc == null)
            && s.CreatedAtUtc < cutoffUtc
            && (s.ConfirmedAtUtc == null || s.ConfirmedAtUtc < cutoffUtc)
            && (s.LastSeenAtUtc == null || s.LastSeenAtUtc < cutoffUtc)
            && !s.ListSubscriptions.Any()
            && !s.PageSubscriptions.Any()
            && !s.Tokens.Any(t => t.CreatedAtUtc >= cutoffUtc)
            && !_dbContext.SubscriptionEvents.Any(e => e.SubscriberId == s.Id && e.OccurredAtUtc >= cutoffUtc)
            && !_dbContext.NotificationSendRecipients.Any(
                r => r.SubscriberId == s.Id && (r.Status == "Pending" || r.Status == "Sending"));

    public async Task<int> PurgeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default)
    {
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (seen, deleted) = await PurgeBatchAsync(cutoffUtc, cancellationToken);
            total += deleted;
            if (seen < _batchSize) return total;
        }
    }

    private Task<(int Seen, int Deleted)> PurgeBatchAsync(DateTime cutoffUtc, CancellationToken cancellationToken) =>
        _dbContext.ExecuteInTransactionAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();

            var candidates = await _dbContext.Subscribers.IgnoreQueryFilters()
                .Where(Lapsed(cutoffUtc))
                .OrderBy(s => s.Id)
                .Select(s => s.Id)
                .Take(_batchSize)
                .ToArrayAsync(cancellationToken);
            if (candidates.Length == 0) return (0, 0);

            // The module's lock order: recipient rows, then subscriber rows, both by id.
            await _dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM notification_send_recipients
                WHERE subscriber_id = ANY({candidates})
                ORDER BY id
                FOR UPDATE
                """).ToListAsync(cancellationToken);
            await _dbContext.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM subscribers
                WHERE id = ANY({candidates})
                ORDER BY id
                FOR UPDATE
                """).ToListAsync(cancellationToken);

            // Asked again under the locks: anything that changed since the first read keeps its row.
            var ids = await _dbContext.Subscribers.IgnoreQueryFilters()
                .Where(s => candidates.Contains(s.Id))
                .Where(Lapsed(cutoffUtc))
                .Select(s => s.Id)
                .ToArrayAsync(cancellationToken);
            if (ids.Length == 0) return (candidates.Length, 0);

            var recipientRows = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE notification_send_recipients SET subscriber_id = NULL, last_error = NULL,
                    sent_to_email = CASE WHEN status = 'Sending' THEN sent_to_email END
                WHERE subscriber_id = ANY({ids})
                """, cancellationToken);
            var ledgerRows = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE subscription_events SET subscriber_id = NULL WHERE subscriber_id = ANY({ids})
                """, cancellationToken);
            var deleted = await _dbContext.Subscribers
                .Where(s => ids.Contains(s.Id))
                .ExecuteDeleteAsync(cancellationToken);

            // Counts only, never an address. The automatic audit cannot see an ExecuteDelete.
            _dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "Subscriber",
                EntityId = "lapsed-subscribers",
                Action = "PurgeLapsed",
                NewValues = JsonSerializer.Serialize(new { subscriberRows = deleted, recipientRows, ledgerRows, cutoffUtc }),
                Timestamp = _clock.GetUtcNow().UtcDateTime,
                UserId = "system"
            });
            await _dbContext.SaveChangesAsync(cancellationToken);

            return (candidates.Length, deleted);
        }, cancellationToken);
}
