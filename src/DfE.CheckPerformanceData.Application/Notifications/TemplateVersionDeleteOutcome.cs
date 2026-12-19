namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What deleting (or checking whether to allow deleting) a version produced.</summary>
public sealed record TemplateVersionDeleteOutcome
{
    public required TemplateVersionDeleteStatus Status { get; init; }
    public TemplateVersionDeleteBlock? Block { get; init; }
    public int SendCount { get; init; }
    public DateTime? ScheduledFromUtc { get; init; }
}
