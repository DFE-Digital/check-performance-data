namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What a create or edit form posts.</summary>
public sealed record NotificationRuleInput
{
    public string? Name { get; init; }

    /// <summary>Chosen when a rule is created; ignored on edit. Null means a page-published rule.</summary>
    public string? Trigger { get; init; }

    public string? ScopePathPrefix { get; init; }

    /// <summary>List joined rules only: the key of one mailing list, or blank for every list.</summary>
    public string? ScopeListKey { get; init; }
    public string? EmailTemplateKey { get; init; }
    public bool IsEnabled { get; init; }
}
