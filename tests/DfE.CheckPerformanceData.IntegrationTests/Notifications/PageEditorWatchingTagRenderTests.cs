using DfE.CheckPerformanceData.IntegrationTests.Fixtures;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>Renders the "people are watching this page" tag shown beside the page status tags in the editor.</summary>
public sealed class PageEditorWatchingTagRenderTests
{
    private const string Partial = "/Views/ContentPage/_WatchingTag.cshtml";

    [Fact]
    public async Task Editor_ShowsOnePersonIsWatching_ForOneFollower()
    {
        var html = await RazorPartialRenderer.RenderAsync(Partial, 1);

        Assert.Contains("govuk-tag govuk-tag--blue", html);
        Assert.Contains("1 person is watching this page", html);
    }

    [Fact]
    public async Task Editor_ShowsThousandsSeparator_For1247Followers()
    {
        var html = await RazorPartialRenderer.RenderAsync(Partial, 1247);

        Assert.Contains("1,247 people are watching this page", html);
    }

    [Fact]
    public async Task Editor_ShowsNoWatchingTag_ForZero()
    {
        var html = await RazorPartialRenderer.RenderAsync(Partial, 0);

        Assert.DoesNotContain("watching this page", html);
    }
}
