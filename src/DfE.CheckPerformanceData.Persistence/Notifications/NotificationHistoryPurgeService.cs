using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes old send headers and old subscription events (see
/// <see cref="INotificationHistoryPurgeService"/>). Each batch is one transaction: one DELETE and
/// one audit entry with the count. A stop between batches leaves no batch half done and none
/// unaudited.
/// <para>
/// A send header goes when it finished (or was stopped) before the cutoff and no recipient row or
/// digest item points at it. Both keys cascade, so the conditions are on the DELETE itself, not
/// only on the batch choice. The recipient purge deletes the rows first, after a shorter period.
/// A summary run (<c>notification_digest_runs</c>) keeps the id of a deleted send. Nothing reads
/// that id. The automatic audit cannot see these deletes, so each batch writes its own entry.
/// </para>
/// </summary>
public sealed class NotificationHistoryPurgeService : INotificationHistoryPurgeService
{
    private const string AuditEntityId = "notification-history";

    private readonly IPortalDbContext _dbContext;
    private readonly int _batchSize;
    private readonly TimeProvider _clock;

    public NotificationHistoryPurgeService(
        IPortalDbContext dbContext, int batchSize = 1000, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _dbContext = dbContext;
        _batchSize = batchSize;
    }

    public async Task<NotificationHistoryPurgeResult> PurgeAsync(
        DateTime cutoffUtc, CancellationToken cancellationToken = default)
    {
        var sends = await PurgeInBatchesAsync(
            "NotificationSend", "sends", cutoffUtc, DeleteSendBatchAsync, cancellationToken);
        var events = await PurgeInBatchesAsync(
            "SubscriptionEvent", "events", cutoffUtc, DeleteEventBatchAsync, cancellationToken);
        return new NotificationHistoryPurgeResult(sends, events);
    }

    private async Task<int> PurgeInBatchesAsync(
        string entityType, string countName, DateTime cutoffUtc,
        Func<DateTime, CancellationToken, Task<int>> deleteBatch, CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var deleted = await _dbContext.ExecuteInTransactionAsync(async () =>
            {
                _dbContext.ChangeTracker.Clear();
                var count = await deleteBatch(cutoffUtc, cancellationToken);
                if (count == 0) return 0;

                // Counts only. The automatic audit cannot see a raw DELETE.
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = entityType,
                    EntityId = AuditEntityId,
                    Action = "PurgeHistory",
                    NewValues = JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        [countName] = count,
                        ["cutoffUtc"] = cutoffUtc
                    }),
                    Timestamp = _clock.GetUtcNow().UtcDateTime,
                    UserId = "system"
                });
                await _dbContext.SaveChangesAsync(cancellationToken);
                return count;
            }, cancellationToken);

            total += deleted;
            if (deleted < _batchSize) return total;
        }
    }

    // The conditions are repeated on the DELETE: a send chosen for the batch that gains a row
    // before the delete takes its lock must not take that row with it through the cascade.
    private Task<int> DeleteSendBatchAsync(DateTime cutoffUtc, CancellationToken cancellationToken) =>
        _dbContext.Database.ExecuteSqlAsync($"""
            DELETE FROM notification_sends s
            WHERE s.id IN (
                SELECT c.id FROM notification_sends c
                WHERE COALESCE(c.completed_at_utc, c.cancelled_at_utc) < {cutoffUtc}
                  AND NOT EXISTS (SELECT 1 FROM notification_send_recipients r WHERE r.notification_send_id = c.id)
                  AND NOT EXISTS (SELECT 1 FROM notification_digest_items i WHERE i.notification_send_id = c.id)
                ORDER BY c.id
                LIMIT {_batchSize})
              AND COALESCE(s.completed_at_utc, s.cancelled_at_utc) < {cutoffUtc}
              AND NOT EXISTS (SELECT 1 FROM notification_send_recipients r WHERE r.notification_send_id = s.id)
              AND NOT EXISTS (SELECT 1 FROM notification_digest_items i WHERE i.notification_send_id = s.id)
            """, cancellationToken);

    private Task<int> DeleteEventBatchAsync(DateTime cutoffUtc, CancellationToken cancellationToken) =>
        _dbContext.Database.ExecuteSqlAsync($"""
            DELETE FROM subscription_events
            WHERE id IN (
                SELECT id FROM subscription_events
                WHERE occurred_at_utc < {cutoffUtc}
                ORDER BY occurred_at_utc
                LIMIT {_batchSize})
            """, cancellationToken);
}
