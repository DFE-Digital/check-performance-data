using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyUnconfirmedSignupsFormModel
{
    public required bool DeleteEnabled { get; init; }
    public string? Days { get; init; }
    public string? DaysError { get; init; }

    /// <summary>The stored values the form loaded with. A save is refused when they changed.</summary>
    public string? Version { get; init; }

    /// <summary>A problem with the whole form, such as another admin saving first.</summary>
    public string? Error { get; init; }

    /// <summary>The shortest wait allowed: the configured life of a confirm link, in days.</summary>
    public required int MinDays { get; init; }
}
