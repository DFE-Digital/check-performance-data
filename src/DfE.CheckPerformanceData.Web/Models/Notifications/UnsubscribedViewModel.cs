using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class UnsubscribedViewModel
{
    public required bool Succeeded { get; init; }
}
