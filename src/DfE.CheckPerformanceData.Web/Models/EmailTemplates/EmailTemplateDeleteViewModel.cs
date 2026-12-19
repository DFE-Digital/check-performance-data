using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateDeleteViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required EmailTemplateVersionDto Version { get; init; }
    public required TemplateVersionDeleteOutcome Check { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];

    /// <summary>Whether this render followed a POST that was refused, rather than the initial GET.
    /// A refused GET shows the refusal as an inset only; a refused POST shows it as an error
    /// summary, matching how every other form on this page reports a problem.</summary>
    public bool Posted { get; init; }
}
