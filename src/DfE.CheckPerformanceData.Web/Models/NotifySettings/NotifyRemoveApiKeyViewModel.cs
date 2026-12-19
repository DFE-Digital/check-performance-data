using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyRemoveApiKeyViewModel
{
    public required int Version { get; init; }
    public required string Last4 { get; init; }
    public required bool WillFallBackToConfiguration { get; init; }
}
