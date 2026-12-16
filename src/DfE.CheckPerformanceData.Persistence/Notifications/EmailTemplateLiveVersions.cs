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
/// <summary>A live template version locked for an enqueue: its row id, version number and subject.</summary>
internal sealed record LockedLiveVersion(Guid Id, int VersionId, string Subject);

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

    /// <summary>
    /// The version of a template that is live at <paramref name="nowUtc"/>, read for an enqueue and
    /// locked FOR SHARE (with its template row) until the caller's transaction ends. A schedule, a
    /// cancel, a delete or an archive that would end its live status waits for the enqueue, so a
    /// send never names a version that lost live status before the send committed. The lock may
    /// wait for such a change, so the live version is resolved again under it. When it changed,
    /// the new live version is tried once. Null when no version is live. Call it inside the
    /// transaction that saves the send.
    /// </summary>
    public static async Task<LockedLiveVersion?> LockLiveAsync(
        IPortalDbContext db, Guid templateId, DateTime nowUtc, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var candidate = await LiveRowAsync(db, templateId, nowUtc, ct);
            if (candidate is null) return null;

            if (!await TryLockVersionAsync(db, candidate.Id, ct)) continue;

            // Read again under the lock. Each statement sees what is committed now, so a change
            // the lock waited for is seen here.
            var confirmed = await LiveRowAsync(db, templateId, nowUtc, ct);
            if (confirmed?.Id == candidate.Id) return confirmed;
        }

        return null;
    }

    /// <summary>
    /// Takes FOR SHARE on a version row and its template row. False when the version is deleted or
    /// its template archived, as seen after any wait. The caller then resolves the live version
    /// again under the lock, because a change it waited for can move live status to another version.
    /// </summary>
    public static async Task<bool> TryLockVersionAsync(IPortalDbContext db, Guid versionId, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM email_template_versions v
            JOIN email_templates t ON t.id = v.email_template_id
            WHERE v.id = {versionId} AND v.deleted_at_utc IS NULL AND t.archived_at_utc IS NULL
            FOR SHARE
            """).ToListAsync(ct);
        return locked.Count > 0;
    }

    private static async Task<LockedLiveVersion?> LiveRowAsync(
        IPortalDbContext db, Guid templateId, DateTime nowUtc, CancellationToken ct)
    {
        if (!await db.EmailTemplates.AnyAsync(t => t.Id == templateId && t.ArchivedAtUtc == null, ct)) return null;

        var windows = await WindowsAsync(db, [templateId], ct);
        if (LiveAt(windows.GetValueOrDefault(templateId, []), nowUtc) is not { } live) return null;

        return await db.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.VersionId == live && v.DeletedAtUtc == null)
            .Select(v => new LockedLiveVersion(v.Id, v.VersionId, v.Subject))
            .SingleOrDefaultAsync(ct);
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
