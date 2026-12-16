using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The one check behind "no two lists share a name". Mailing lists and page follower lists live in
// different tables, so a database index cannot enforce it. Both admin services call this.
internal static class ListNameQueries
{
    // A transaction-scoped advisory lock that every list name write takes before it checks the
    // name: mailing list creates and renames, and page follower list names. No index spans the
    // two tables, so without it two writers could both see a name free. Released at commit, so it
    // is safe on a pooled, retried connection. Outside a transaction it does nothing.
    public static Task LockNamesAsync(IPortalDbContext db, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext('mailing_list_names'))", cancellationToken);

    // True when the name equals, without case and trimmed:
    // - the name of a mailing list that is not deleted,
    // - a name an admin stored for a page's followers,
    // - the default name of a live page with no stored name, in either of its two forms.
    // The excluded list or page is the one being named, so it does not clash with itself.
    public static async Task<bool> IsTakenAsync(
        IPortalDbContext db, string name, Guid? excludeListId, Guid? excludePageId,
        CancellationToken cancellationToken)
    {
        var normalised = ListNames.Normalise(name);
        if (normalised.Length == 0) return false;

        var lists = db.MailingLists.Where(l => l.Name.Trim().ToLower() == normalised);
        if (excludeListId is { } listId) lists = lists.Where(l => l.Id != listId);
        if (await lists.AnyAsync(cancellationToken)) return true;

        var stored = db.PageFollowerLists.Where(l => l.NameNormalised == normalised);
        if (excludePageId is { } storedPageId) stored = stored.Where(l => l.PageNodeId != storedPageId);
        if (await stored.AnyAsync(cancellationToken)) return true;

        // The query filter on PageNodes leaves out deleted pages.
        var prefix = ListNames.DefaultPrefix.ToLowerInvariant();
        var defaults = db.PageNodes
            .Where(p => !db.PageFollowerLists.Any(l => l.PageNodeId == p.Id))
            .Where(p => prefix + p.Title.Trim().ToLower() == normalised
                || prefix + p.Title.Trim().ToLower() + " (/" + p.Path.ToLower() + ")" == normalised);
        if (excludePageId is { } pageId) defaults = defaults.Where(p => p.Id != pageId);
        return await defaults.AnyAsync(cancellationToken);
    }
}
