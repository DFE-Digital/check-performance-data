namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record EmailTriggerDefinition(
    string Trigger, string Label, string Hint, IReadOnlyList<TemplatePlaceholder> Placeholders);
