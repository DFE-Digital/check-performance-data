namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One line of a template's history. Draft saves are not recorded.</summary>
public sealed record EmailTemplateHistoryEntry
{
    public required DateTime OccurredAtUtc { get; init; }
    public string? Actor { get; init; }
    public required string Action { get; init; }
    public string? Detail { get; init; }
    public string Description => EmailTemplateEventActions.Describe(Action, Detail);
}
