using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateCreateViewModel
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Trigger { get; init; }
    public required IReadOnlyList<EmailTriggerDefinition> Triggers { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}
