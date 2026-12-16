namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The outcome of a create or edit. Field names match <see cref="NotificationRuleInput"/>'s
/// own property names so the view can bind inline errors.</summary>
public sealed record NotificationRuleSaveResult
{
    public Guid? Id { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> Errors { get; init; } = [];
    public bool Succeeded => Errors.Count == 0;
}
