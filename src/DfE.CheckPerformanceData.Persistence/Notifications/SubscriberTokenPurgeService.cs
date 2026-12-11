using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes subscriber tokens past their expiry. A token with no expiry is never touched, because
/// the filter on the expiry column is false for NULL. Each batch is its own statement, so a stop
/// between batches leaves no row half deleted.
/// </summary>
public sealed class SubscriberTokenPurgeService : ISubscriberTokenPurgeService
{
    private readonly IPortalDbContext _dbContext;
    private readonly int _batchSize;

    public SubscriberTokenPurgeService(IPortalDbContext dbContext, int batchSize = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _dbContext = dbContext;
        _batchSize = batchSize;
    }

    public async Task<int> PurgeExpiredAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var deleted = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM subscriber_tokens
                WHERE id IN (
                    SELECT id FROM subscriber_tokens
                    WHERE expires_at_utc < {nowUtc}
                    LIMIT {_batchSize})
                """, cancellationToken);

            total += deleted;
            if (deleted < _batchSize) return total;
        }
    }
}
