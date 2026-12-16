using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyUnconfirmedSignupsFormModel
{
    public required bool DeleteEnabled { get; init; }
    public string? Days { get; init; }
    public string? DaysError { get; init; }
}
