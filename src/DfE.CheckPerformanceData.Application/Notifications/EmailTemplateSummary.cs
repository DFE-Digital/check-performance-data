namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A template and the state of its two interesting versions.</summary>
public sealed record EmailTemplateSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string Trigger { get; init; }

    /// <summary>The version live right now. Null when nothing is currently in use.</summary>
    public int? PublishedVersion { get; init; }

    /// <summary>The highest non-deleted version, only when it has no dates — the version an
    /// administrator is working on. Null when the newest version already has dates.</summary>
    public int? DraftVersion { get; init; }

    /// <summary>The highest non-deleted version, deleted or not counted.</summary>
    public required int LatestVersion { get; init; }

    /// <summary>The next version due to start after now, if any.</summary>
    public int? NextScheduledVersion { get; init; }
    public DateTime? NextScheduledFromUtc { get; init; }

    /// <summary>When the template was archived, and by whom. Null while it is active.</summary>
    public DateTime? ArchivedAtUtc { get; init; }
    public string? ArchivedBy { get; init; }
    public bool IsArchived => ArchivedAtUtc is not null;

    /// <summary>True while the newest version has no dates — an unpublished draft exists.</summary>
    public bool HasUnpublishedDraft => DraftVersion is not null;
}
