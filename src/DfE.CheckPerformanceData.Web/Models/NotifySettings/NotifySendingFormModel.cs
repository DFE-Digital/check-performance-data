using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifySendingFormModel
{
    public required int Version { get; init; }
    public bool? SendingEnabled { get; init; }
    public string? Error { get; init; }
}
