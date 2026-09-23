namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A template and the state of its two interesting versions.</summary>
public sealed record EmailTemplateSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }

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
    public required DateTime CreatedAtUtc { get; init; }
    public string? CreatedBy { get; init; }
    public DateTime? PublishedAtUtc { get; init; }
    public string? PublishedBy { get; init; }
}

/// <summary>A template rendered for one recipient: subject and body with placeholders filled.</summary>
public sealed record RenderedTemplate
{
    public required string Subject { get; init; }
    public required string Body { get; init; }
}

/// <summary>
/// What a body may refer to. Validated when a draft is saved so a missing placeholder is caught by
/// the person writing it, not by a 400 from Notify part-way through a send to four thousand people.
/// </summary>
public sealed record TemplatePlaceholder(string Name, string Description);
