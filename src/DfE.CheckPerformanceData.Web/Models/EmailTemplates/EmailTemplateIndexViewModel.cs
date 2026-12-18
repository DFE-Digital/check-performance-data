using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateIndexViewModel
{
    /// <summary>The page of templates to show, paged by the CMS:PageLength setting.</summary>
    public required AdminListPage<EmailTemplateSummary> Templates { get; init; }

    /// <summary>Which templates the list shows. Active unless the visitor chose otherwise.</summary>
    public TemplateListFilter Filter { get; init; } = TemplateListFilter.Active;

    /// <summary>"Showing 12 active templates", "Showing 1 archived template", "Showing 3 templates".</summary>
    public string CountText
    {
        get
        {
            var count = Templates.Total;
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

    /// <summary>The link to another page of the list. It keeps the filter.</summary>
    public string PageUrl(int page) => $"/admin/notifications/templates?show={Filter.ToQueryValue()}&page={page}";

    public static string TriggerLabel(string trigger) =>
        EmailTemplateCatalogue.ForTrigger(trigger)?.Label ?? trigger;
}
