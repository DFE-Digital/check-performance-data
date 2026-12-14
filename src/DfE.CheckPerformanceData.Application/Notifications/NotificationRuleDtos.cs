namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Who a rule's emails go to. Only one audience exists today — a page's watchers.</summary>
public static class NotificationRuleAudiences
{
    public const string PageWatchers = "PageWatchers";

    /// <summary>The one person whose own action fired the rule, such as the person who joined a list.</summary>
    public const string TriggeringSubscriber = "TriggeringSubscriber";
}

/// <summary>Why a rule is not currently sending anything, if it is not.</summary>
public enum NotificationRuleProblem
{
    None,
    TemplateMissing,
    TemplateNotPublished,
    TemplateForAnotherTrigger
}

/// <summary>A rule as the admin screens read it: the row plus everything needed to describe it.</summary>
public sealed record NotificationRuleView
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string Trigger { get; init; }
    public required string ScopePathPrefix { get; init; }

    /// <summary>The key of the one mailing list a List joined rule covers; empty covers every list.</summary>
    public string ScopeListKey { get; init; } = string.Empty;

    /// <summary>The name of the list at <see cref="ScopeListKey"/>, or null when none is named or it is gone.</summary>
    public string? ScopeListName { get; init; }

    public required string EmailTemplateKey { get; init; }
    public string? TemplateName { get; init; }
    public int? TemplatePublishedVersion { get; init; }
    public int? TemplateNextScheduledVersion { get; init; }
    public DateTime? TemplateNextScheduledFromUtc { get; init; }
    public required string Audience { get; init; }
    public required bool IsEnabled { get; init; }
    public required NotificationRuleProblem Problem { get; init; }

    /// <summary>False when nothing at <see cref="ScopePathPrefix"/> exists yet — a hint, not an error.</summary>
    public required bool ScopeHasPage { get; init; }

    public required string Sentence { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>Enabled and not broken — what the publish path will actually consider.</summary>
    public bool IsEffective => IsEnabled && Problem == NotificationRuleProblem.None;
}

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

/// <summary>The outcome of a create or edit. Field names match <see cref="NotificationRuleInput"/>'s
/// own property names so the view can bind inline errors.</summary>
public sealed record NotificationRuleSaveResult
{
    public Guid? Id { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> Errors { get; init; } = [];
    public bool Succeeded => Errors.Count == 0;
}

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
