using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

public sealed class MultiSeriesChartRenderTests
{
    private const string ViewPath = "/Views/Shared/Charts/_MultiSeriesChart.cshtml";

    [Fact]
    public async Task WithData_HasRoleImgANonEmptyAriaLabelAndATitle()
    {
        var html = await RazorPartialRenderer.RenderAsync(ViewPath, Model());

        Assert.Contains("role=\"img\"", html);
        Assert.Contains("<title>Test chart</title>", html);
        var ariaStart = html.IndexOf("aria-label=\"", StringComparison.Ordinal);
        Assert.True(ariaStart >= 0);
        var ariaEnd = html.IndexOf('"', ariaStart + "aria-label=\"".Length);
        var ariaLabel = html[(ariaStart + "aria-label=\"".Length)..ariaEnd];
        Assert.False(string.IsNullOrWhiteSpace(ariaLabel));
    }

    [Fact]
    public async Task WithData_HasADetailsTableWithEveryValue()
    {
        var points = new[] { DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1), DateTime.UtcNow };
        var model = new MultiSeriesChartModel
        {
            Points = points,
            Title = "Test chart",
            YAxisLabel = "Count",
            ValueFormat = "0.0",
            Series =
            [
                new ChartSeries("A", "#1d70b8", ChartMarker.Circle, [1.5, 20, 300]),
                new ChartSeries("B", "#00703c", ChartMarker.Square, [0, 4, 7])
            ]
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("<details", html);
        Assert.Contains("1.5", html);
        Assert.Contains("300.0", html);
        Assert.Contains("4.0", html);
    }

    [Fact]
    public async Task WithFortyPoints_TheTableIsNotCapped()
    {
        var points = Enumerable.Range(0, 40).Select(i => DateTime.UtcNow.AddDays(-40 + i)).ToList();
        var values = Enumerable.Range(0, 40).Select(i => (double)i).ToList();
        var model = new MultiSeriesChartModel
        {
            Points = points,
            Title = "Forty",
            YAxisLabel = "Count",
            Series = [new ChartSeries("A", "#1d70b8", ChartMarker.Circle, values)]
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        var rowCount = System.Text.RegularExpressions.Regex.Matches(html, "govuk-table__row").Count;
        // thead row + 40 body rows, each row opens with the class at least once.
        Assert.True(rowCount >= 40);
    }

    [Fact]
    public async Task WithNoPoints_StillDrawsAxesATitleAndATable()
    {
        var model = new MultiSeriesChartModel
        {
            Points = [],
            Title = "Empty chart",
            YAxisLabel = "Count",
            Series = [new ChartSeries("A", "#1d70b8", ChartMarker.Circle, [])],
            EmptyMessage = "No data here."
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("role=\"img\"", html);
        Assert.Contains("<title>Empty chart</title>", html);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(html, "<line").Count >= 2,
            "Expected at least the two axis lines to be drawn even with no data.");
        Assert.Contains("<details", html);
        Assert.Contains("No data here.", html);
        Assert.Contains("no data.", html);
    }

    [Fact]
    public async Task AllZeroValues_DrawsAFlatLine_WithoutNaN()
    {
        var points = new[] { DateTime.UtcNow.AddDays(-1), DateTime.UtcNow };
        var model = new MultiSeriesChartModel
        {
            Points = points,
            Title = "Zeroes",
            YAxisLabel = "Count",
            Series = [new ChartSeries("A", "#1d70b8", ChartMarker.Circle, [0, 0])]
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.DoesNotContain("NaN", html);
        Assert.DoesNotContain("Infinity", html);
    }

    [Fact]
    public async Task EachSeriesUsesADistinctMarkerShape()
    {
        var html = await RazorPartialRenderer.RenderAsync(ViewPath, Model());

        Assert.Contains("<circle", html);
        Assert.Contains("<rect", html);
        var legendItems = System.Text.RegularExpressions.Regex.Matches(
            html, "sa-chart__legend-item").Count;
        Assert.Equal(2, legendItems);
    }

    [Theory]
    [InlineData(ChartSummaryMode.Total, "total")]
    [InlineData(ChartSummaryMode.Latest, "at the end of the period")]
    [InlineData(ChartSummaryMode.Average, "average")]
    public async Task SummaryModes_ProduceTheDocumentedAriaText(ChartSummaryMode mode, string expectedFragment)
    {
        var points = new[] { DateTime.UtcNow.AddDays(-1), DateTime.UtcNow };
        var model = new MultiSeriesChartModel
        {
            Points = points,
            Title = "Modes",
            YAxisLabel = "Count",
            SummaryMode = mode,
            Series = [new ChartSeries("A", "#1d70b8", ChartMarker.Circle, [1, 2])]
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains(expectedFragment, html);
    }

    [Fact]
    public async Task TextIsEncoded()
    {
        var points = new[] { DateTime.UtcNow.AddDays(-1), DateTime.UtcNow };
        var model = new MultiSeriesChartModel
        {
            Points = points,
            Title = "Encoding",
            YAxisLabel = "Count",
            Series = [new ChartSeries("<b>x</b>", "#1d70b8", ChartMarker.Circle, [1, 2])]
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.DoesNotContain("<b>x</b>", html);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", html);
    }

    private static MultiSeriesChartModel Model()
    {
        var points = new[] { DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1), DateTime.UtcNow };
        return new MultiSeriesChartModel
        {
            Points = points,
            Title = "Test chart",
            YAxisLabel = "Count",
            Series =
            [
                new ChartSeries("Series A", "#1d70b8", ChartMarker.Circle, [1, 2, 3]),
                new ChartSeries("Series B", "#00703c", ChartMarker.Square, [4, 5, 6])
            ]
        };
    }
}
