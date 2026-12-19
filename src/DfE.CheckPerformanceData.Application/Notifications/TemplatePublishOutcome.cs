namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What publishing a draft produced, including its validation errors if it was refused.</summary>
public sealed record TemplatePublishOutcome
{
    public required TemplatePublishStatus Status { get; init; }
    public int? VersionId { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}
