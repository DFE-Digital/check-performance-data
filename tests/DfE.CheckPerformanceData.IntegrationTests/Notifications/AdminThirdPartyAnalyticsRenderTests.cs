using DfE.CheckPerformanceData.Application.SiteAssets;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Subscriber administration shows email addresses, names and search terms on the page and in the
/// URL, so the tag manager and the session-recording script must not be on it at all. These render
/// the real admin pages through the real layouts, with both scripts enabled and consent granted, so
/// the assertions cover what the layouts actually emit rather than the layout's source text.
/// </summary>
public sealed class AdminThirdPartyAnalyticsRenderTests
{
    private static Task<string> RenderSubscriberSearchAsync(string path) =>
        AdminPageRenderer.RenderAsync(
            "/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel { Query = new SubscriberSearchQuery() },
            path);

    [Fact]
    public async Task SubscriberSearchPage_LoadsNeitherTheTagManagerNorSessionRecording()
    {
        var html = await RenderSubscriberSearchAsync("/admin/notifications/subscribers");

        Assert.Contains("Find a subscriber", html);
        Assert.DoesNotContain("clarity.ms", html);
        Assert.DoesNotContain("googletagmanager", html);
        Assert.DoesNotContain("GTM-TEST123", html);
        Assert.DoesNotContain("clarity-test-project", html);
    }

    [Theory]
    [InlineData("/admin/notifications/suppressions")]
    [InlineData("/admin/notifications/lists")]
    [InlineData("/ADMIN/Notifications/Subscribers/3f2c")]
    public async Task EveryPathUnderAdminNotifications_LoadsNeitherScript(string path)
    {
        var html = await RenderSubscriberSearchAsync(path);

        Assert.DoesNotContain("clarity.ms", html);
        Assert.DoesNotContain("googletagmanager", html);
    }

    [Fact]
    public async Task AdminLandingPage_StillLoadsBothScripts_WhenConsentIsGranted()
    {
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Admin/Index.cshtml", new AdminLandingViewModel(), "/admin");

        Assert.Contains("clarity.ms", html);
        Assert.Contains("googletagmanager", html);
        Assert.Contains("window.loadGtm();", html);
        Assert.Contains("window.loadClarity();", html);
    }

    [Fact]
    public async Task AdminLandingPage_DoesNotStartEitherScript_WithoutConsent()
    {
        // The landing-page case above only means something if consent is what switches the scripts
        // on, so this pins the other side of it.
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Admin/Index.cshtml", new AdminLandingViewModel(), "/admin", analyticsConsentGranted: false);

        Assert.DoesNotContain("window.loadGtm();", html);
        Assert.DoesNotContain("window.loadClarity();", html);
    }

    private static readonly SiteAssetContent SiteAssetsOn =
        new("h1{color:red}", "console.log(1)", true, true, "20260930153012", "20260930153012");

    [Theory]
    [InlineData("/admin/notifications/subscribers")]
    [InlineData("/admin/notifications/lists")]
    public async Task NotificationPages_LinkTheCustomCss_ButNotTheCustomJavaScript(string path)
    {
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/SubscriberAdmin/Index.cshtml",
            new SubscriberSearchViewModel { Query = new SubscriberSearchQuery() },
            path, siteAssetContent: SiteAssetsOn);

        Assert.Contains("/cms/custom.css", html);
        Assert.DoesNotContain("/cms/custom.js", html);
    }

    [Fact]
    public async Task AdminLandingPage_LinksBothCustomAssets()
    {
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Admin/Index.cshtml", new AdminLandingViewModel(), "/admin", siteAssetContent: SiteAssetsOn);

        Assert.Contains("/cms/custom.css", html);
        Assert.Contains("/cms/custom.js", html);
    }
}
