using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateVersionsViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }

    /// <summary>The page of versions to show, newest first, paged by the CMS:PageLength setting.</summary>
    public required AdminListPage<EmailTemplateVersionDto> Versions { get; init; }

    /// <summary>The highest of all the template's versions, not only of this page. 0 when there are
    /// none.</summary>
    public int HighestVersionId { get; init; }

    /// <summary>The instant the status of each version is worked out at, from the service.</summary>
    public required DateTime NowUtc { get; init; }

    /// <summary>How many deleted versions are hidden from this list — shown as a line under the
    /// table so the gap in the version numbering is explained.</summary>
    public int DeletedCount { get; init; }

    /// <summary>Whether the viewer holds the publish key — governs the Schedule/Change dates/Delete
    /// links and the deleted-versions count line.</summary>
    public bool CanManageDates { get; init; }

    /// <summary>Set when the template is archived: the page is read-only and offers no changes.</summary>
    public DateTime? ArchivedAtUtc { get; init; }
    public string? ArchivedBy { get; init; }
    public bool IsArchived => ArchivedAtUtc is not null;

    /// <summary>The page of what happened to the template as a whole, newest first.</summary>
    public AdminListPage<EmailTemplateHistoryEntry> History { get; init; } = new([], 0, 1, AdminListPaging.DefaultPageSize);

    /// <summary>The link to another page of the versions. It keeps the page of the history.</summary>
    public string VersionsPageUrl(int page) => PageUrl(page, History.Page);

    /// <summary>The link to another page of the history. It keeps the page of the versions.</summary>
    public string HistoryPageUrl(int page) => PageUrl(Versions.Page, page);

    private string PageUrl(int versionsPage, int historyPage) =>
        $"/admin/notifications/templates/{Id}/versions?versionsPage={versionsPage}&historyPage={historyPage}";

    // The draft is the HIGHEST version, and only when that version has no dates — the same rule
    // EmailTemplateService uses to decide what SaveDraftAsync updates. The highest version comes from
    // every version, because the highest version is not on a later page. Scheduling version 2 leaves
    // version 1 undated-but-superseded too, so "highest undated" alone would wrongly point Edit at it
    // once version 1's own window lapses.
    public bool IsDraft(EmailTemplateVersionDto version) =>
        HighestVersionId > 0 && version.PublishFromUtc is null && version.VersionId == HighestVersionId;

    // A stored "saved by" or "dates set by" value is a DfE Sign-in subject id — a GUID with nothing
    // readable in it — and this admin area has no directory lookup to turn one into a name. Showing
    // it as-is would put a meaningless string in front of an administrator, so this shows a clear
    // label instead. "system" is not a subject id at all — it is what the seed migration stamps on
    // a template's first, always-published version — so it gets its own label rather than being
    // misattributed to a person who never touched it.
    public static string DisplayUser(string? userId) => userId switch
    {
        null or "" => "—",
        "system" => "Automatically, when the service started",
        _ => "An administrator"
    };
}
