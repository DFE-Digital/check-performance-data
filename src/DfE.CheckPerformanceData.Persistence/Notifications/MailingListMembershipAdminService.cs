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

    public MailingListMembershipAdminService(IPortalDbContext dbContext) => _dbContext = dbContext;

    public async Task<int> RemoveAsync(
        Guid mailingListId, IReadOnlyCollection<Guid> subscriberIds, string actor,
        CancellationToken cancellationToken = default)
    {
        var ids = subscriberIds.Distinct().ToList();
        if (ids.Count == 0) return 0;

        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('cpd.subscription_change_source', {SubscriptionEventSources.Admin}, true)",
                cancellationToken);

            var removed = await _dbContext.ListSubscriptions
                .Where(s => s.MailingListId == mailingListId && ids.Contains(s.SubscriberId))
                .ExecuteDeleteAsync(cancellationToken);

            if (removed > 0)
            {
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "MailingList",
                    EntityId = mailingListId.ToString(),
                    Action = "RemoveMember",
                    NewValues = JsonSerializer.Serialize(new { requested = ids.Count, removed, subscriberIds = ids }),
                    Timestamp = DateTime.UtcNow,
                    UserId = actor
                });
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            return removed;
        }, cancellationToken);
    }
}
