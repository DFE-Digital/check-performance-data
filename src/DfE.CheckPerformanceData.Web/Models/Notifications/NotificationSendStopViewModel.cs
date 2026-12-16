using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class NotificationSendStopViewModel
{
    public required NotificationSendSummary Send { get; init; }
}
