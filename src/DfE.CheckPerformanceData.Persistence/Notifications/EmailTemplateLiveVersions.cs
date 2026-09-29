using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Which template version is live at a moment, using the same resolver CMS pages use, fed each
/// template's non-deleted version windows. There is no cached flag: the page model's own cached
/// "current" column goes stale because nothing sweeps it when a scheduled start or end passes, and a
/// template flag would go stale the same way — at exactly the moment a stale value would pick the
/// wrong words.
/// </summary>
internal static class EmailTemplateLiveVersions
{
    /// <summary>Every non-deleted version's window, grouped by template. One query. Pass a specific
    /// set of template ids to scope it, or null for every template.</summary>
    public static async Task<Dictionary<Guid, List<PageVersionWindow>>> WindowsAsync(
        IPortalDbContext db, IReadOnlyCollection<Guid>? templateIds, CancellationToken ct)
    {
        var query = db.EmailTemplateVersions.Where(v => v.DeletedAtUtc == null);
        if (templateIds is not null)
        {
            query = query.Where(v => templateIds.Contains(v.EmailTemplateId));
        }

        var rows = await query
            .Select(v => new { v.EmailTemplateId, v.VersionId, v.PublishFromUtc, v.PublishToUtc })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.EmailTemplateId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => new PageVersionWindow(r.VersionId, r.PublishFromUtc, r.PublishToUtc)).ToList());
    }

    /// <summary>The version live at <paramref name="nowUtc"/>, or null when nothing is.</summary>
    public static int? LiveAt(IEnumerable<PageVersionWindow> windows, DateTime nowUtc) =>
        LiveVersionResolver.Resolve(windows, nowUtc);

    /// <summary>The earliest window starting after <paramref name="nowUtc"/> — for "scheduled from …"
    /// copy and the health panel's gap rows. Ties are broken the same way resolution breaks them:
    /// the higher version wins, though two versions starting in the same instant is vanishingly rare.</summary>
    public static PageVersionWindow? NextScheduled(IEnumerable<PageVersionWindow> windows, DateTime nowUtc) =>
        windows
            .Where(w => w.PublishFrom is { } from && from > nowUtc)
            .OrderBy(w => w.PublishFrom)
            .ThenByDescending(w => w.VersionId)
            .FirstOrDefault();
}
