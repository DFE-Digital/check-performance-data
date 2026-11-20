using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Admin view of page followers. The count is one per page_subscriptions row, the same as
// SubscriptionReader.CountPageFollowersAsync, so the Pages screen and the editor tab agree.
// PageSubscription has no navigation to PageNode (the soft-delete filter would hide a deleted
// page and its followers with it), so titles come from a join on the id that ignores the filter.
public sealed class PageFollowerAdminService : IPageFollowerAdminService
{
    private readonly IPortalDbContext _dbContext;

    public PageFollowerAdminService(IPortalDbContext dbContext) => _dbContext = dbContext;

    public async Task<AdminPagedResult<PageFollowerPageRow>> ListPagesAsync(
        string? filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        (page, pageSize) = Clamp(page, pageSize);

        var pages =
            from s in _dbContext.PageSubscriptions.GroupBy(s => s.PageNodeId)
                .Select(g => new { PageId = g.Key, Count = g.Count() })
            join p in _dbContext.PageNodes.IgnoreQueryFilters() on s.PageId equals p.Id
            select new { s.PageId, p.Title, p.Path, s.Count, Deleted = p.DeletedDate != null };

        var term = filter?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var like = $"%{Escape(term)}%";
            pages = pages.Where(p => EF.Functions.ILike(p.Title, like, "\\"));
        }

        var total = await pages.CountAsync(cancellationToken);
        var rows = await pages
            .OrderBy(p => p.Title).ThenBy(p => p.PageId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        return new AdminPagedResult<PageFollowerPageRow>(
            rows.Select(r => new PageFollowerPageRow(r.PageId, r.Title, r.Path, r.Count, r.Deleted)).ToList(),
            total);
    }

    public async Task<PageFollowerPageInfo?> GetPageAsync(
        Guid pageId, CancellationToken cancellationToken = default)
    {
        var info = await _dbContext.PageNodes.IgnoreQueryFilters()
            .Where(p => p.Id == pageId)
            .Select(p => new { p.Title, p.Path, Deleted = p.DeletedDate != null })
            .SingleOrDefaultAsync(cancellationToken);
        if (info is null) return null;

        var count = await _dbContext.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId, cancellationToken);
        return new PageFollowerPageInfo(pageId, info.Title, info.Path, info.Deleted, count);
    }

    public async Task<AdminPagedResult<PageFollowerRow>> GetFollowersAsync(
        Guid pageId, string? filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        (page, pageSize) = Clamp(page, pageSize);

        var query = _dbContext.PageSubscriptions.Where(s => s.PageNodeId == pageId);

        var term = filter?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var like = $"%{Escape(term)}%";
            query = query.Where(s =>
                EF.Functions.ILike(s.Subscriber.EmailNormalised, like, "\\")
                || (s.Subscriber.DisplayName != null && EF.Functions.ILike(s.Subscriber.DisplayName, like, "\\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(s => s.Subscriber.EmailNormalised).ThenBy(s => s.SubscriberId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new PageFollowerRow(
                s.SubscriberId, s.Subscriber.EmailNormalised, s.Subscriber.DisplayName, s.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        return new AdminPagedResult<PageFollowerRow>(rows, total);
    }

    public async Task<int> UnsubscribeAsync(
        Guid pageId, IReadOnlyCollection<Guid> subscriberIds, string actor,
        CancellationToken cancellationToken = default)
    {
        var ids = subscriberIds.Distinct().ToList();
        if (ids.Count == 0) return 0;

        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // The ledger triggers read this setting to tag the Removed events the delete below
            // fires. Transaction-local, so it cannot leak onto another request's connection.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('cpd.subscription_change_source', {SubscriptionEventSources.Admin}, true)",
                cancellationToken);

            var removed = await _dbContext.PageSubscriptions
                .Where(s => s.PageNodeId == pageId && ids.Contains(s.SubscriberId))
                .ExecuteDeleteAsync(cancellationToken);

            if (removed > 0)
            {
                // Counts and ids only — never an address or a name.
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Page",
                    EntityId = pageId.ToString(),
                    Action = "UnsubscribeFollowers",
                    NewValues = JsonSerializer.Serialize(new { requested = ids.Count, removed, subscriberIds = ids }),
                    Timestamp = DateTime.UtcNow,
                    UserId = actor
                });
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            return removed;
        }, cancellationToken);
    }

    private static (int Page, int PageSize) Clamp(int page, int pageSize) =>
        (Math.Max(page, 1), Math.Clamp(pageSize, 1, 200));

    private static string Escape(string term) =>
        term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
