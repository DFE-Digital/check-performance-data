using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record NotificationRulesIndexViewModel
{
    public required IReadOnlyList<NotificationRuleView> Rules { get; init; }
    public string? Result { get; init; }
    public string? Error { get; init; }
}
