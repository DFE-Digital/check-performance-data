namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests). Back link, then the
// page's own flash banner, then the Notify status banner, then the body — in that order, because
// GDS expects the back link first and the page's own flash banner before the status banner.
public sealed class NotificationsAdminLayoutViewTests
{
    private static string ReadLayout()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "_NotificationsAdminLayout.cshtml"));
        return File.ReadAllText(path);
    }

    [Fact]
    public void NestsUnderTheAdminLayout()
    {
        var view = ReadLayout();

        Assert.Contains("Layout = \"_AdminLayout\"", view);
    }

    [Fact]
    public void RendersInOrder_BackLink_PageBanner_StatusBanner_Body()
    {
        var view = ReadLayout();

        var backLinkIndex = view.IndexOf("RenderSection(\"BackLink\"", StringComparison.Ordinal);
        var pageBannerIndex = view.IndexOf("RenderSection(\"PageBanner\"", StringComparison.Ordinal);
        var statusBannerIndex = view.IndexOf("Component.InvokeAsync(\"NotifyStatus\"", StringComparison.Ordinal);
        // The doc comment above the render calls also mentions "RenderBody()" in prose, so the
        // real call is found searching forward from the status banner rather than from the start.
        var bodyIndex = view.IndexOf("@RenderBody()", statusBannerIndex, StringComparison.Ordinal);

        Assert.True(backLinkIndex >= 0);
        Assert.True(pageBannerIndex > backLinkIndex);
        Assert.True(statusBannerIndex > pageBannerIndex);
        Assert.True(bodyIndex > statusBannerIndex);
    }

    [Fact]
    public void InvokesTheStatusComponentInBannerDisplay()
    {
        var view = ReadLayout();

        Assert.Contains("new { display = NotifyStatusDisplay.Banner }", view);
    }

    [Fact]
    public void ForwardsTheScriptsSectionToTheAdminLayout()
    {
        var view = ReadLayout();

        Assert.Contains("@section Scripts", view);
        Assert.Contains("RenderSection(\"Scripts\", required: false)", view);
    }
}
