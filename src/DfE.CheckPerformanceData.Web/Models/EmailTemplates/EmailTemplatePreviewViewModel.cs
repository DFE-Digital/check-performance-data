using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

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
