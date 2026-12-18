using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateDetailsViewModel
{
    public required Guid Id { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }

    public uint? Version { get; init; }
    public string? Key { get; init; }
    public string? TriggerLabel { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
}
