using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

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

    /// <summary>The revision of the words in the form (see <see cref="EmailTemplateEditForm"/>).
    /// Null when the template has no version yet.</summary>
    public int? RevisionVersion { get; init; }
    public int? RevisionMinor { get; init; }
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
