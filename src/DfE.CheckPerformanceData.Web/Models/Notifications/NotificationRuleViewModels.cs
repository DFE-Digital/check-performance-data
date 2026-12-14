using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record NotificationRulesIndexViewModel
{
    public required IReadOnlyList<NotificationRuleView> Rules { get; init; }
    public string? Result { get; init; }
    public string? Error { get; init; }
}

/// <summary>Create and edit share one view (<c>Edit.cshtml</c>) and one bound shape.</summary>
public sealed class NotificationRuleFormModel
{
    public Guid? Id { get; set; }
    public string? Name { get; set; }
    public string? ScopePathPrefix { get; set; }
    public string? EmailTemplateKey { get; set; }
    public bool IsEnabled { get; set; }

    /// <summary>When the rule sends. Chosen on create; shown as text and posted back unchanged on edit.</summary>
    public string? Trigger { get; set; }

    /// <summary>List joined rules only: the key of one mailing list, or blank for every list.</summary>
    public string? ScopeListKey { get; set; }

    public IReadOnlyList<SelectListItem> ListOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> TemplateOptions { get; set; } = [];

    /// <summary>
    /// Whether any template is actually published, independent of <see cref="TemplateOptions"/>'s
    /// count — which also carries the fixed "Select a template" placeholder and, when editing a
    /// rule whose current template is missing or unpublished, a labelled option for it.
    /// </summary>
    public bool HasPublishedTemplates { get; set; }
}
