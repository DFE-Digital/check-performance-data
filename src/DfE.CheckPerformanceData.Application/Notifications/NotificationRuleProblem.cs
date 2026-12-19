namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Why a rule is not currently sending anything, if it is not.</summary>
public enum NotificationRuleProblem
{
    None,
    TemplateMissing,
    TemplateNotPublished,
    TemplateForAnotherTrigger
}
