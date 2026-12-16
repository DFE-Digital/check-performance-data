namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record TemplateRestoreOutcome
{
    public required TemplateRestoreStatus Status { get; init; }
}
