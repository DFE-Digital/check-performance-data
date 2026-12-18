using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateIndexViewModel
{
    public required IReadOnlyList<EmailTemplateSummary> Templates { get; init; }

    /// <summary>Which templates the list shows. Active unless the visitor chose otherwise.</summary>
    public TemplateListFilter Filter { get; init; } = TemplateListFilter.Active;

    /// <summary>How many templates match the filter across all pages. Null means this page holds them all.</summary>
    public int? Total { get; init; }

    public int Page { get; init; } = 1;

    public int TotalPages { get; init; } = 1;

    /// <summary>The link to a page of this list, keeping the filter.</summary>
    public string PageUrl(int page)
    {
        var parts = new List<string>();
        if (Filter != TemplateListFilter.Active) parts.Add($"show={Filter.ToQueryValue()}");
        if (page > 1) parts.Add($"page={page}");
        return "/admin/notifications/templates" + (parts.Count == 0 ? "" : "?" + string.Join("&", parts));
    }

    /// <summary>"Showing 12 active templates", "Showing 1 archived template", "Showing 3 templates".</summary>
    public string CountText
    {
        get
        {
            var count = Total ?? Templates.Count;
            var noun = count == 1 ? "template" : "templates";
            var qualifier = Filter switch
            {
                TemplateListFilter.Active => "active ",
                TemplateListFilter.Archived => "archived ",
                _ => ""
            };
            return $"Showing {count} {qualifier}{noun}";
        }
    }

    public string EmptyText => Filter switch
    {
        TemplateListFilter.Active => "There are no active templates.",
        TemplateListFilter.Archived => "There are no archived templates.",
        _ => "There are no email templates yet."
    };

    public static string TriggerLabel(string trigger) =>
        EmailTemplateCatalogue.ForTrigger(trigger)?.Label ?? trigger;
}
