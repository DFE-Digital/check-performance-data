namespace DfE.CheckPerformanceData.Application.Notifications;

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
