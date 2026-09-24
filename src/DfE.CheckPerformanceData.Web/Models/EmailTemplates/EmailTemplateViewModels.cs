using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateIndexViewModel
{
    public required IReadOnlyList<EmailTemplateSummary> Templates { get; init; }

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
    public int? DraftVersion { get; init; }
    public DateTime? DraftSavedAtUtc { get; init; }
    public string? DraftSavedBy { get; init; }
    public required bool CanPublish { get; init; }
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

    // The draft is the HIGHEST version, and only when that version is unpublished — the same rule
    // EmailTemplateService uses to decide what SaveDraftAsync updates. Publishing version 2 leaves
    // version 1 unpublished too, so "highest unpublished" alone would wrongly point Edit at it.
    public bool IsDraft(EmailTemplateVersionDto version) =>
        Versions.Count > 0 && !version.IsPublished && version.VersionId == Versions.Max(v => v.VersionId);
}

public sealed record EmailTemplatePreviewViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int VersionId { get; init; }
    public required bool IsPublished { get; init; }
    public required bool IsDraft { get; init; }
    public required string TriggerLabel { get; init; }
    public required EmailTemplatePreview Preview { get; init; }
    public required IReadOnlyList<(string Name, string Value)> SampleValues { get; init; }
    public IReadOnlyList<string> MarkdownWarnings { get; init; } = [];
}
