using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Persistence.Entities;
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
    private readonly TimeProvider _clock;

    public PageFollowerAdminService(IPortalDbContext dbContext, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _clock = clock ?? TimeProvider.System;
    }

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
            .Skip(PageOffset.Skip(page, pageSize)).Take(pageSize)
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
                || (s.Subscriber.DisplayName != null && EF.Functions.ILike(s.Subscriber.DisplayName, like, "\\"))
                || (s.FirstName != null && EF.Functions.ILike(s.FirstName, like, "\\"))
                || (s.LastName != null && EF.Functions.ILike(s.LastName, like, "\\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(s => s.Subscriber.EmailNormalised).ThenBy(s => s.SubscriberId)
            .Skip(PageOffset.Skip(page, pageSize)).Take(pageSize)
            .Select(s => new
            {
                s.SubscriberId, s.Subscriber.EmailNormalised, s.Subscriber.DisplayName, s.CreatedAtUtc,
                SignedIn = s.Subscriber.UserSub != null, s.FirstName, s.LastName
            })
            .ToListAsync(cancellationToken);

        // A follower who is not signed in has no DfE Sign-in name. The name they gave on the follow
        // form, if the widget asked for one, takes its place.
        return new AdminPagedResult<PageFollowerRow>(
            rows.Select(r => new PageFollowerRow(
                    r.SubscriberId, r.EmailNormalised,
                    r.DisplayName ?? NameOrNull(r.FirstName, r.LastName),
                    r.CreatedAtUtc, r.SignedIn))
                .ToList(),
            total);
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

            var removed = await SubscriptionRemoval.RemoveAsync(
                _dbContext, s => ids.Contains(s.Id), pageId, null, cancellationToken, clock: _clock);

            if (removed > 0)
            {
                // Counts and ids only — never an address or a name.
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Page",
                    EntityId = pageId.ToString(),
                    Action = "UnsubscribeFollowers",
                    NewValues = JsonSerializer.Serialize(new { requested = ids.Count, removed, subscriberIds = ids }),
                    Timestamp = _clock.GetUtcNow().UtcDateTime,
                    UserId = actor
                });
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            return removed;
        }, cancellationToken);
    }

    public async Task<PageListName?> GetPageListNameAsync(
        Guid pageId, CancellationToken cancellationToken = default)
    {
        // A deleted page keeps its name, because the Pages screen still lists its followers.
        var page = await _dbContext.PageNodes.IgnoreQueryFilters()
            .Where(p => p.Id == pageId)
            .Select(p => new { p.Title, p.Path })
            .SingleOrDefaultAsync(cancellationToken);
        if (page is null) return null;

        var stored = await _dbContext.PageFollowerLists
            .Where(l => l.PageNodeId == pageId)
            .Select(l => l.Name)
            .SingleOrDefaultAsync(cancellationToken);
        if (stored is not null) return new PageListName(stored, IsCustom: true);

        // The default is not stored. When another list has it, the page path makes it unique.
        var plain = ListNames.DefaultFor(page.Title);
        var taken = await ListNameQueries.IsTakenAsync(_dbContext, plain, null, pageId, cancellationToken);
        return new PageListName(taken ? ListNames.DefaultWithPathFor(page.Title, page.Path) : plain, IsCustom: false);
    }

    public async Task<PageListNameResult> SetPageListNameAsync(
        Guid pageId, string? name, string actor, CancellationToken cancellationToken = default)
    {
        var ownsTransaction = _dbContext.Database.CurrentTransaction is null;
        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared inside the delegate, so a retried transaction starts clean.
            if (ownsTransaction) _dbContext.ChangeTracker.Clear();

            // The same lock as the mailing list create and rename, so a page list and a mailing
            // list cannot both take one name.
            await ListNameQueries.LockNamesAsync(_dbContext, cancellationToken);
            return await SetPageListNameUnderLockAsync(pageId, name, actor, cancellationToken);
        }, cancellationToken);
    }

    private async Task<PageListNameResult> SetPageListNameUnderLockAsync(
        Guid pageId, string? name, string actor, CancellationToken cancellationToken)
    {
        // Only a live page can be named. The query filter leaves out deleted pages.
        if (!await _dbContext.PageNodes.AnyAsync(p => p.Id == pageId, cancellationToken))
            return PageListNameResult.PageNotFound;

        var wanted = name?.Trim() ?? "";
        if (wanted.Length > ListNames.MaxLength) return PageListNameResult.TooLong;

        var before = (await GetPageListNameAsync(pageId, cancellationToken))!;
        var row = await _dbContext.PageFollowerLists.SingleOrDefaultAsync(l => l.PageNodeId == pageId, cancellationToken);

        if (wanted.Length == 0)
        {
            if (row is null) return PageListNameResult.Cleared;
            _dbContext.PageFollowerLists.Remove(row);
            AddRenameAudit(pageId, before.Name, null, actor);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return PageListNameResult.Cleared;
        }

        if (row is not null && row.Name == wanted) return PageListNameResult.Saved;

        if (await ListNameQueries.IsTakenAsync(_dbContext, wanted, null, pageId, cancellationToken))
            return PageListNameResult.Duplicate;

        if (row is null)
        {
            row = new PageFollowerList { PageNodeId = pageId };
            _dbContext.PageFollowerLists.Add(row);
        }
        row.Name = wanted;
        row.NameNormalised = ListNames.Normalise(wanted);
        row.UpdatedAtUtc = _clock.GetUtcNow().UtcDateTime;
        row.UpdatedBy = actor;
        AddRenameAudit(pageId, before.Name, wanted, actor);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.UniqueViolation
        })
        {
            // Two pages took the same name at the same time. The unique index refuses the second.
            // The refused row and its audit entry must not stay tracked for the next save.
            _dbContext.ChangeTracker.RejectPendingChanges();
            return PageListNameResult.Duplicate;
        }

        return PageListNameResult.Saved;
    }

    // List names are not personal data, so the audit entry holds both. A null new name means the
    // list went back to its default name.
    private void AddRenameAudit(Guid pageId, string oldName, string? newName, string actor) =>
        _dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "Page",
            EntityId = pageId.ToString(),
            Action = "RenameFollowerList",
            OldValues = JsonSerializer.Serialize(new { listName = oldName }),
            NewValues = JsonSerializer.Serialize(new { listName = newName, isDefault = newName is null }),
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = actor
        });

    private static (int Page, int PageSize) Clamp(int page, int pageSize) =>
        (Math.Max(page, 1), Math.Clamp(pageSize, 1, 200));

    private static string Escape(string term) =>
        term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string? NameOrNull(string? first, string? last)
    {
        var name = $"{first} {last}".Trim();
        return name.Length == 0 ? null : name;
    }
}
