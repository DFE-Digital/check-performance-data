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

public enum TemplateVersionDeleteBlock { IsLive, IsScheduled, UsedBySends }

public sealed record EmailTemplateVersionDto
{
    public required Guid Id { get; init; }
    public required int VersionId { get; init; }

    /// <summary>Live right now — the resolver's pick for this template's non-deleted windows.</summary>
    public required bool IsLive { get; init; }
    public DateTime? PublishFromUtc { get; init; }
    public DateTime? PublishToUtc { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public required int MinorVersion { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public string? CreatedBy { get; init; }
    public DateTime? UpdatedAtUtc { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>When and by whom this version's dates were last set.</summary>
    public DateTime? PublishedAtUtc { get; init; }
    public string? PublishedBy { get; init; }

    /// <summary>Filled by <c>GetVersionsAsync</c>: whether the history's Delete link should be
    /// offered, and if not, why.</summary>
    public bool CanDelete { get; init; }
    public TemplateVersionDeleteBlock? DeleteBlockedBy { get; init; }
    public int SendCount { get; init; }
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

public enum TemplateScheduleStatus { Scheduled, NoChange, NotFound, Invalid }

/// <summary>What scheduling or cancelling a version's dates produced.</summary>
public sealed record TemplateScheduleOutcome
{
    public required TemplateScheduleStatus Status { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}

public enum TemplateVersionDeleteStatus { Deleted, NotFound, Refused }

/// <summary>What deleting (or checking whether to allow deleting) a version produced.</summary>
public sealed record TemplateVersionDeleteOutcome
{
    public required TemplateVersionDeleteStatus Status { get; init; }
    public TemplateVersionDeleteBlock? Block { get; init; }
    public int SendCount { get; init; }
    public DateTime? ScheduledFromUtc { get; init; }
}

/// <summary>Allowed and Refused come from a check; Archived and Refused from an attempt.</summary>
public enum TemplateArchiveStatus { Allowed, Archived, NotFound, Refused }

/// <summary>What checking, or attempting, the archiving of a whole template produced. Reasons are
/// plain English and only filled when the status is Refused.</summary>
public sealed record TemplateArchiveOutcome
{
    public required TemplateArchiveStatus Status { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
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

/// <summary>Restored: the template is active again. AlreadyActive: it was never archived, so
/// nothing changed.</summary>
public enum TemplateRestoreStatus { Restored, AlreadyActive, NotFound }

public sealed record TemplateRestoreOutcome
{
    public required TemplateRestoreStatus Status { get; init; }
}

/// <summary>The codes stored for each kind of template history entry.</summary>
public static class EmailTemplateEventActions
{
    public const string Created = "Created";
    public const string NameChanged = "NameChanged";
    public const string DescriptionChanged = "DescriptionChanged";
    public const string VersionPublished = "VersionPublished";
    public const string VersionScheduled = "VersionScheduled";
    public const string VersionUnscheduled = "VersionUnscheduled";
    public const string VersionDeleted = "VersionDeleted";
    public const string Archived = "Archived";
    public const string Restored = "Restored";

    /// <summary>The sentence shown in the history table for one stored entry.</summary>
    public static string Describe(string action, string? detail) => action switch
    {
        Created => "Created",
        NameChanged => $"Name changed {detail}".TrimEnd(),
        DescriptionChanged => "Description changed",
        VersionPublished => $"Version {detail} published",
        VersionScheduled => $"Version {detail} scheduled",
        VersionUnscheduled => $"Version {detail} unscheduled",
        VersionDeleted => $"Version {detail} deleted",
        Archived => "Archived",
        Restored => "Restored",
        _ => action
    };
}

/// <summary>One line of a template's history. Draft saves are not recorded.</summary>
public sealed record EmailTemplateHistoryEntry
{
    public required DateTime OccurredAtUtc { get; init; }
    public string? Actor { get; init; }
    public required string Action { get; init; }
    public string? Detail { get; init; }
    public string Description => EmailTemplateEventActions.Describe(Action, Detail);
}
