namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which email templates the admin list shows. Active is the default.</summary>
public enum TemplateListFilter { Active, All, Archived }

public static class TemplateListFilters
{
    /// <summary>Reads the <c>show</c> query value. Anything missing or unknown means Active.</summary>
    public static TemplateListFilter Parse(string? show) => show?.Trim().ToLowerInvariant() switch
    {
        "all" => TemplateListFilter.All,
        "archived" => TemplateListFilter.Archived,
        _ => TemplateListFilter.Active
    };

    public static string ToQueryValue(this TemplateListFilter filter) => filter switch
    {
        TemplateListFilter.All => "all",
        TemplateListFilter.Archived => "archived",
        _ => "active"
    };
}
