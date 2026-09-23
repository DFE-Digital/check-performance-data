namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A template and the state of its two interesting versions.</summary>
public sealed record EmailTemplateSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string Trigger { get; init; }

    /// <summary>The version every send renders. Null when nothing has been published yet.</summary>
    public int? PublishedVersion { get; init; }

    /// <summary>The highest version. Equal to <see cref="PublishedVersion"/> when there is no draft.</summary>
    public required int LatestVersion { get; init; }

    /// <summary>True when the newest version is not the published one — an unpublished draft exists.</summary>
    public bool HasUnpublishedDraft => PublishedVersion != LatestVersion;
}

public sealed record EmailTemplateVersionDto
{
    public required Guid Id { get; init; }
    public required int VersionId { get; init; }
    public required bool IsPublished { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public required int MinorVersion { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public string? CreatedBy { get; init; }
    public DateTime? UpdatedAtUtc { get; init; }
    public string? UpdatedBy { get; init; }
    public DateTime? PublishedAtUtc { get; init; }
    public string? PublishedBy { get; init; }
}

/// <summary>The draft and the published version of one template, read-only (no draft is created).</summary>
public sealed record EmailTemplateDetail
{
    public required EmailTemplateSummary Summary { get; init; }
    public EmailTemplateVersionDto? Draft { get; init; }
    public EmailTemplateVersionDto? Published { get; init; }
}

public enum TemplatePublishStatus
{
    Published,
    NothingToPublish,
    Invalid
}

/// <summary>What publishing a draft produced, including its validation errors if it was refused.</summary>
public sealed record TemplatePublishOutcome
{
    public required TemplatePublishStatus Status { get; init; }
    public int? VersionId { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}

/// <summary>
/// A template rendered for one recipient: subject and body with placeholders filled. A URL
/// placeholder that failed the link guard is dropped from <see cref="RejectedLinks"/> rather than
/// inserted — see <see cref="IsSendable"/>.
/// </summary>
public sealed record RenderedTemplate
{
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public IReadOnlyList<string> RejectedLinks { get; init; } = [];

    /// <summary>False when at least one URL placeholder was rejected and must not be sent as-is.</summary>
    public bool IsSendable => RejectedLinks.Count == 0;
}
