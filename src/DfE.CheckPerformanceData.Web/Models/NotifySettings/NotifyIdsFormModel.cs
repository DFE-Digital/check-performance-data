using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyIdsFormModel
{
    public required int Version { get; init; }
    public string? GenericEmailTemplateId { get; init; }
    public string? GenericEmailTemplateIdError { get; init; }
    public string? ReplyToId { get; init; }
    public string? ReplyToIdError { get; init; }
}
