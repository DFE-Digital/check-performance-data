using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Removes people from a mailing list on an administrator's request. It follows the same steps as
// PageFollowerAdminService.UnsubscribeAsync: the ledger triggers read a transaction-local setting
// to tag the Removed events, and one audit entry holds ids and counts.
public sealed class MailingListMembershipAdminService : IMailingListMembershipAdminService
{
    private readonly IPortalDbContext _dbContext;
    private readonly TimeProvider _clock;

    public MailingListMembershipAdminService(IPortalDbContext dbContext, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<int> RemoveAsync(
        Guid mailingListId, IReadOnlyCollection<Guid> subscriberIds, string actor,
        CancellationToken cancellationToken = default)
    {
        var ids = subscriberIds.Distinct().ToList();
        if (ids.Count == 0) return 0;

        // A retried transaction runs the delegate again on this context. The tracker is cleared
        // first, so an audit entry added by the failed attempt is not saved twice. Only when this
        // call starts the transaction: a caller's own unsaved work must not be detached.
        var ownsTransaction = _dbContext.Database.CurrentTransaction is null;
        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            if (ownsTransaction) _dbContext.ChangeTracker.Clear();

            await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('cpd.subscription_change_source', {SubscriptionEventSources.Admin}, true)",
                cancellationToken);

            // The audit names the people taken off this list, not every id the form posted.
            var memberIds = await _dbContext.ListSubscriptions.IgnoreQueryFilters()
                .Where(s => s.MailingListId == mailingListId && ids.Contains(s.SubscriberId))
                .Select(s => s.SubscriberId)
                .Distinct()
                .ToListAsync(cancellationToken);

            var removed = await SubscriptionRemoval.RemoveAsync(
                _dbContext, s => ids.Contains(s.Id), null, mailingListId, cancellationToken, clock: _clock);

            if (removed > 0)
            {
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "MailingList",
                    EntityId = mailingListId.ToString(),
                    Action = "RemoveMember",
                    NewValues = JsonSerializer.Serialize(new { requested = ids.Count, removed, subscriberIds = memberIds }),
                    Timestamp = _clock.GetUtcNow().UtcDateTime,
                    UserId = actor
                });
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            return removed;
        }, cancellationToken);
    }
}
