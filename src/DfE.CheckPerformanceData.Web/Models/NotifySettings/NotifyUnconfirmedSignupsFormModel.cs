using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyUnconfirmedSignupsFormModel
{
    public required bool DeleteEnabled { get; init; }
    public string? Days { get; init; }
    public string? DaysError { get; init; }

    /// <summary>The shortest wait allowed: the configured life of a confirm link, in days.</summary>
    public required int MinDays { get; init; }
}
