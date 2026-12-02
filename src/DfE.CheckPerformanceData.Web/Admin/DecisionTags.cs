using DfE.CheckPerformanceData.Application.RulesEngine;

namespace DfE.CheckPerformanceData.Web.Admin;

/// <summary>
/// The GOV.UK tag for a rules-engine outcome. The admin requests list and the request details
/// page (#882) both show it, so the words and colours are in one place.
/// </summary>
public static class DecisionTags
{
    public static string CssClass(DecisionStatus status) => status switch
    {
        DecisionStatus.AutoApproved => "govuk-tag--green",
        DecisionStatus.AutoRejected => "govuk-tag--red",
        _ => "govuk-tag--yellow"
    };

    public static string Text(DecisionStatus status) => status switch
    {
        DecisionStatus.AutoApproved => "Auto approved",
        DecisionStatus.AutoRejected => "Auto rejected",
        _ => "Scrutiny"
    };
}
