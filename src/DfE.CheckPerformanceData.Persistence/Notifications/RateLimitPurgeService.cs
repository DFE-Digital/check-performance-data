using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes ended rate-limit windows. The table stores when a window opened, not how long it lasts,
/// so the caller passes a cutoff that every window written by the service has already passed. A
/// row that is deleted early would reset a count part-way through a window, so the cutoff errs
/// old. Each batch is its own statement, so a stop between batches leaves no row half deleted.
/// </summary>
public sealed class RateLimitPurgeService : IRateLimitPurgeService
{
    private readonly IPortalDbContext _dbContext;
    private readonly int _batchSize;

    public RateLimitPurgeService(IPortalDbContext dbContext, int batchSize = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _dbContext = dbContext;
        _batchSize = batchSize;
    }

    public async Task<int> PurgeEndedWindowsAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default)
    {
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var deleted = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM notification_rate_limits
                WHERE key IN (
                    SELECT key FROM notification_rate_limits
                    WHERE window_start_utc < {cutoffUtc}
                    LIMIT {_batchSize})
                  AND window_start_utc < {cutoffUtc}
                """, cancellationToken);

            total += deleted;
            if (deleted < _batchSize) return total;
        }
    }
}
