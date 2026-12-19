namespace DfE.CheckPerformanceData.Application.Notifications;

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

    /// <summary>The row version the edit form carries back. A save refuses when the row changed.</summary>
    public uint Version { get; init; }

    /// <summary>Enabled and not broken — what the publish path will actually consider.</summary>
    public bool IsEffective => IsEnabled && Problem == NotificationRuleProblem.None;
}
