using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record NotificationRulesIndexViewModel
{
    /// <summary>The page of rules to show, paged by the CMS:PageLength setting.</summary>
    public required AdminListPage<NotificationRuleView> Rules { get; init; }
    public string? Result { get; init; }
    public string? Error { get; init; }

    public static string PageUrl(int page) => $"/admin/notifications/rules?page={page}";
}
