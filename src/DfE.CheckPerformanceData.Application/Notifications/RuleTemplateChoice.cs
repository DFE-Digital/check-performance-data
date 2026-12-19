namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One template a rule form may offer. <see cref="Trigger"/> is set only when the form
/// groups templates by trigger (a new rule, whose trigger is not fixed yet).</summary>
public sealed record RuleTemplateChoice(string Key, string Label, string? Trigger);
