namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The rule (if any) that applies to a page being published, and what it authorises sending.</summary>
public sealed record ResolvedNotificationRule
{
    public required Guid RuleId { get; init; }
    public required string RuleKey { get; init; }
    public required string RuleName { get; init; }
    public required Guid TemplateId { get; init; }
    public required string TemplateKey { get; init; }
    public required string TemplateName { get; init; }
    public required Guid TemplateVersionId { get; init; }
    public required int TemplateVersion { get; init; }
}
