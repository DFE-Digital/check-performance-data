using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateRestoreViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
}
