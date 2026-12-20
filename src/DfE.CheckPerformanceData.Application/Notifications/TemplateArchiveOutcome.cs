namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What checking, or attempting, the archiving of a whole template produced. Reasons are
/// plain English and only filled when the status is Refused.</summary>
public sealed record TemplateArchiveOutcome
{
    public required TemplateArchiveStatus Status { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
}
