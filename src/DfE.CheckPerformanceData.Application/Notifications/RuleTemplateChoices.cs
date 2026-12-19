namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record RuleTemplateChoices(IReadOnlyList<RuleTemplateChoice> Choices, bool HasPublished);
