using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateIndexViewModel
{
    public required IReadOnlyList<EmailTemplateSummary> Templates { get; init; }

    /// <summary>Which templates the list shows. Active unless the visitor chose otherwise.</summary>
    public TemplateListFilter Filter { get; init; } = TemplateListFilter.Active;

    /// <summary>"Showing 12 active templates", "Showing 1 archived template", "Showing 3 templates".</summary>
    public string CountText
    {
        get
        {
            var noun = Templates.Count == 1 ? "template" : "templates";
            var qualifier = Filter switch
            {
                TemplateListFilter.Active => "active ",
                TemplateListFilter.Archived => "archived ",
                _ => ""
            };
            return $"Showing {Templates.Count} {qualifier}{noun}";
        }
    }

    public string EmptyText => Filter switch
    {
        TemplateListFilter.Active => "There are no active templates.",
        TemplateListFilter.Archived => "There are no archived templates.",
        _ => "There are no email templates yet."
    };

    public static string TriggerLabel(string trigger) =>
        EmailTemplateCatalogue.ForTrigger(trigger)?.Label ?? trigger;
}

public sealed record EmailTemplateCreateViewModel
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Trigger { get; init; }
    public required IReadOnlyList<EmailTriggerDefinition> Triggers { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}

/// <summary>Bound form fields only — a separate record from the display view model so posting
/// extra fields (id, key, trigger) cannot change anything the form does not show.</summary>
public sealed record EmailTemplateEditForm
{
    public string? Subject { get; init; }
    public string? Body { get; init; }
}

public sealed record EmailTemplateEditViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Key { get; init; }
    public string? Description { get; init; }
    public required string TriggerLabel { get; init; }
    public required IReadOnlyList<TemplatePlaceholder> Placeholders { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public int? PublishedVersion { get; init; }
    public DateTime? LiveFromUtc { get; init; }
    public DateTime? LiveToUtc { get; init; }
    public int? NextScheduledVersion { get; init; }
    public DateTime? NextScheduledFromUtc { get; init; }
    public int? DraftVersion { get; init; }
    public DateTime? DraftSavedAtUtc { get; init; }
    public string? DraftSavedBy { get; init; }
    public required bool CanPublish { get; init; }

    /// <summary>When the template was archived, and by whom. Null while it is active. An archived
    /// template's pages are read-only.</summary>
    public DateTime? ArchivedAtUtc { get; init; }
    public string? ArchivedBy { get; init; }
    public bool IsArchived => ArchivedAtUtc is not null;

    /// <summary>True when the signed-in person may archive the template and nothing uses it.</summary>
    public bool CanArchiveTemplate { get; init; }

    /// <summary>Why the template cannot be archived. Empty when it can, or when the person has no
    /// right to archive templates.</summary>
    public IReadOnlyList<string> CannotArchiveReasons { get; init; } = [];

    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
    public IReadOnlyList<string> MarkdownWarnings { get; init; } = [];

    public bool HasUnpublishedDraft => DraftVersion is not null;
}

public sealed record EmailTemplateDetailsViewModel
{
    public required Guid Id { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Key { get; init; }
    public string? TriggerLabel { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}

public sealed record EmailTemplateVersionsViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<EmailTemplateVersionDto> Versions { get; init; }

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

    /// <summary>What happened to the template as a whole, newest first.</summary>
    public IReadOnlyList<EmailTemplateHistoryEntry> History { get; init; } = [];

    // The draft is the HIGHEST version, and only when that version has no dates — the same rule
    // EmailTemplateService uses to decide what SaveDraftAsync updates. Scheduling version 2 leaves
    // version 1 undated-but-superseded too, so "highest undated" alone would wrongly point Edit at it
    // once version 1's own window lapses.
    public bool IsDraft(EmailTemplateVersionDto version) =>
        Versions.Count > 0 && version.PublishFromUtc is null && version.VersionId == Versions.Max(v => v.VersionId);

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

public sealed record EmailTemplatePreviewViewModel
{
    public DateTime? ArchivedAtUtc { get; init; }
    public string? ArchivedBy { get; init; }
    public bool IsArchived => ArchivedAtUtc is not null;
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int VersionId { get; init; }
    public required bool IsLive { get; init; }
    public required bool IsDraft { get; init; }
    public required string TriggerLabel { get; init; }
    public required EmailTemplatePreview Preview { get; init; }
    public required IReadOnlyList<(string Name, string Value)> SampleValues { get; init; }
    public IReadOnlyList<string> MarkdownWarnings { get; init; } = [];
}

public sealed record EmailTemplateScheduleViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int VersionId { get; init; }
    public required string StatusLabel { get; init; }
    public required bool IsLive { get; init; }
    public DateTime? CurrentFromUtc { get; init; }
    public DateTime? CurrentToUtc { get; init; }
    public required bool CanCancel { get; init; }
    public required EmailTemplateScheduleForm Form { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
    public string? NoSuccessorWarning { get; init; }
}

public sealed record EmailTemplateDeleteViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required EmailTemplateVersionDto Version { get; init; }
    public required TemplateVersionDeleteOutcome Check { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];

    /// <summary>Whether this render followed a POST that was refused, rather than the initial GET.
    /// A refused GET shows the refusal as an inset only; a refused POST shows it as an error
    /// summary, matching how every other form on this page reports a problem.</summary>
    public bool Posted { get; init; }
}

public sealed record EmailTemplateArchiveTemplateViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Why the template cannot be archived; empty when it can be.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>True when this page is the answer to a refused archive rather than a first visit.</summary>
    public bool Posted { get; init; }
}

public sealed record EmailTemplateRestoreViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
}

/// <summary>What the shared notice at the top of an archived template's pages needs.</summary>
public sealed record ArchivedNoticeModel(DateTime? ArchivedAtUtc, string? ArchivedBy);
