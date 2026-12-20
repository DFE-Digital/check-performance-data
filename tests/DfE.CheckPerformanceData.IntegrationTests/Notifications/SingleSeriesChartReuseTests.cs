using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Guards the reuse assumption behind "Emails sent over time": that <c>_SingleSeriesChart</c>'s
/// table honours <c>ViewData["sa-inline-row-cap"]</c>, so passing <see cref="int.MaxValue"/> from
/// the notification statistics page carries every bucket rather than the search dashboard's default
/// 20-row cap.
/// </summary>
public sealed class SingleSeriesChartReuseTests
{
    private const string ViewPath = "/Views/Admin/Search/_SingleSeriesChart.cshtml";

    [Fact]
    public async Task WithTheRowCapLifted_TheTableCarriesEveryBucket()
    {
        var buckets = Enumerable.Range(0, 31)
            .Select(i => new VolumeBucket(DateTime.UtcNow.Date.AddDays(-31 + i), i, 0))
            .ToList();
        var model = new SingleSeriesChartModel
        {
            Series = buckets, Title = "Emails sent over time", YAxisLabel = "Emails sent", SeriesColour = "#1d70b8"
        };

        var html = await RazorPartialRenderer.RenderWithViewDataAsync(
            ViewPath, model, new Dictionary<string, object?> { ["sa-inline-row-cap"] = int.MaxValue });

        var rowCount = System.Text.RegularExpressions.Regex.Matches(html, "govuk-table__row").Count;
        Assert.True(rowCount >= 31, $"Expected at least 31 table rows, found {rowCount}.");
        Assert.DoesNotContain("Showing the first", html);
    }
}
