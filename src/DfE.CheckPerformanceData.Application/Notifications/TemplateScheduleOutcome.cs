namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What scheduling or cancelling a version's dates produced.</summary>
public sealed record TemplateScheduleOutcome
{
    public required TemplateScheduleStatus Status { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}
