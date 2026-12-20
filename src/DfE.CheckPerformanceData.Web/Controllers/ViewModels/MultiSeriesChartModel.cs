namespace DfE.CheckPerformanceData.Web.Controllers.ViewModels;

/// <summary>
/// Envelope for the multi-series line chart partial (2–6 series). Same canvas and scale as
/// <see cref="SingleSeriesChartModel"/>'s partial; built as a separate model because a single series
/// carries its values on <c>VolumeBucket</c> directly, while several series need one array of
/// x-positions shared across named, coloured, individually-shaped value arrays.
/// </summary>
public sealed class MultiSeriesChartModel
{
    /// <summary>Ascending x positions. Every series' Values must have the same count as this.</summary>
    public required IReadOnlyList<DateTime> Points { get; init; }

    public required IReadOnlyList<ChartSeries> Series { get; init; }

    public required string Title { get; init; }

    public required string YAxisLabel { get; init; }

    public string XAxisLabel { get; init; } = "Time (UTC)";

    public string FirstColumnHeader { get; init; } = "Period starting (UTC)";

    /// <summary>Table-only row labels (e.g. send subjects) shown alongside the point column when the
    /// x-axis is not itself a clean bucket boundary.</summary>
    public IReadOnlyList<string>? PointLabels { get; init; }

    /// <summary>.NET numeric format string used for both the table cells and the aria summary.</summary>
    public string ValueFormat { get; init; } = "N0";

    /// <summary>Appended after every formatted value — "%" for a rate series.</summary>
    public string ValueSuffix { get; init; } = string.Empty;

    public ChartSummaryMode SummaryMode { get; init; } = ChartSummaryMode.Total;

    public string EmptyMessage { get; init; } = "No data for this period.";
}
