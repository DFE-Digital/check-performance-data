using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

public sealed class DigestItemReader(IPortalDbContext dbContext, TimeProvider? clock = null) : IDigestItemReader
{
    public async Task<IReadOnlyList<DigestPageItem>> GetAsync(
        Guid digestRecipientId, CancellationToken cancellationToken = default)
    {
        // An unfollow deletes the subscription, and the item goes with it, so the rows read here
        // are the follows that still exist.
        var held = await dbContext.NotificationDigestItems
            .Where(i => i.DigestRecipientId == digestRecipientId && i.NotificationSend.PageNodeId != null)
            .Select(i => new { PageNodeId = i.NotificationSend.PageNodeId!.Value, ChangedAtUtc = i.NotificationSend.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        if (held.Count == 0) return [];

        var pageIds = held.Select(h => h.PageNodeId).Distinct().ToList();

        // Read through the soft-delete filter: a deleted page is not listed.
        var pages = await dbContext.PageNodes
            .Where(p => pageIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Path })
            .ToListAsync(cancellationToken);

        var windows = await dbContext.PageNodeVersions
            .Where(v => pageIds.Contains(v.PageNodeId))
            .Select(v => new { v.PageNodeId, Window = new PageVersionWindow(v.VersionId, v.PublishFrom, v.PublishTo, v.SupersededById != null) })
            .ToListAsync(cancellationToken);

        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var live = windows
            .GroupBy(w => w.PageNodeId)
            .Where(g => LiveVersionResolver.Resolve(g.Select(w => w.Window), now) is not null)
            .Select(g => g.Key)
            .ToHashSet();

        var byId = pages.Where(p => live.Contains(p.Id)).ToDictionary(p => p.Id);
        return held
            .Where(h => byId.ContainsKey(h.PageNodeId))
            .Select(h => new DigestPageItem(
                h.PageNodeId, byId[h.PageNodeId].Title, "/" + byId[h.PageNodeId].Path.TrimStart('/'), h.ChangedAtUtc))
            .ToList();
    }
}
