using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateScheduleViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int VersionId { get; init; }
    public required string StatusLabel { get; init; }
    public required bool IsLive { get; init; }
    public DateTime? CurrentFromUtc { get; init; }
    public DateTime? CurrentToUtc { get; init; }
    public required bool CanCancel { get; init; }
    public required EmailTemplateScheduleForm Form { get; init; }
    public IReadOnlyList<TemplateValidationError> Errors { get; init; } = [];
    public string? NoSuccessorWarning { get; init; }
}
