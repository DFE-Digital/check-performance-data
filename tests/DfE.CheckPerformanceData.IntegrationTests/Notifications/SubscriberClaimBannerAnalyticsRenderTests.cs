using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.SiteAssets;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The page after sign-in can say "We linked your email updates for (address)". That page is often
/// a public page where the tag manager, session recording and custom JavaScript run. These render
/// the real layouts, with all of them enabled and consent granted, and check that none loads on the
/// response that shows the address, and that the address is masked for session recording.
/// </summary>
public sealed class SubscriberClaimBannerAnalyticsRenderTests
{
    private const string Address = "head.teacher@school.test";

    private static readonly SiteAssetContent SiteAssetsOn =
        new("h1{color:red}", "console.log(1)", true, true, "20260930153012", "20260930153012");

    // The sign-in callback path: a protected cookie that the middleware reads early in the request.
    private static async Task FromTheSignInCookie(HttpContext context, ITempDataDictionary _)
    {
        var callback = new DefaultHttpContext { RequestServices = context.RequestServices };
        SubscriberClaimNotice.Remember(callback, ReconcileOutcome.Claimed, Address);
        var pair = callback.Response.Headers.SetCookie.Single(h => h!.StartsWith(SubscriberClaimNotice.CookieName + "="))!
            .Split(';')[0];
        context.Request.Headers.Cookie = context.Request.Headers.Cookie + "; " + pair;
        await SubscriberClaimNotice.LoadAsync(context);
    }

    // The dev impersonation path: TempData.
    private static Task FromTempData(HttpContext _, ITempDataDictionary tempData)
    {
        SubscriberClaimNotice.Remember(tempData, ReconcileOutcome.Claimed, Address);
        return Task.CompletedTask;
    }

    public static TheoryData<string> Sources => ["cookie", "tempdata"];

    private static Func<HttpContext, ITempDataDictionary, Task> Source(string source) =>
        source == "cookie" ? FromTheSignInCookie : FromTempData;

    // Services the public layout needs that the admin harness does not register.
    private static void PublicLayoutServices(IServiceCollection services)
    {
        services.AddSingleton(Substitute.For<DfE.CheckPerformanceData.Application.Media.Serving.IMediaUrlBuilder>());
        services.AddSingleton(Substitute.For<DfE.CheckPerformanceData.Application.Media.Widget.IMediaVersionResolver>());
    }

    // The public layout reads the session. A real request has one.
    private static Func<HttpContext, ITempDataDictionary, Task> WithSession(
        Func<HttpContext, ITempDataDictionary, Task>? then = null) => async (context, tempData) =>
    {
        context.Features.Set<ISessionFeature>(new TestSessionFeature());
        // The public layout shows editable content blocks. Each renders its default words here.
        context.RequestServices.GetRequiredService<IContentBlockService>()
            .EnsureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => new ContentBlockDto { Key = call.ArgAt<string>(0), Value = call.ArgAt<string>(2) });
        if (then is not null) await then(context, tempData);
    };

    private sealed class TestSessionFeature : ISessionFeature
    {
        public ISession Session { get; set; } = new InMemorySession();
    }

    private sealed class InMemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> _values = [];
        public bool IsAvailable => true;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public IEnumerable<string> Keys => _values.Keys;
        public void Clear() => _values.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _values.Remove(key);
        public void Set(string key, byte[] value) => _values[key] = value;
        public bool TryGetValue(string key, out byte[] value) => _values.TryGetValue(key, out value!);
    }

    private static void AssertNoThirdPartyScripts(string html)
    {
        Assert.DoesNotContain("clarity.ms", html);
        Assert.DoesNotContain("googletagmanager", html);
        Assert.DoesNotContain("/cms/custom.js", html);
    }

    private static void AssertBannerIsMasked(string html)
    {
        var at = html.IndexOf(Address, StringComparison.Ordinal);
        Assert.True(at > 0, "The banner shows the address.");
        var maskAt = html.LastIndexOf("data-clarity-mask=\"true\"", at, StringComparison.Ordinal);
        var bannerAt = html.LastIndexOf("data-testid=\"subscriber-claimed-banner\"", at, StringComparison.Ordinal);
        Assert.True(maskAt > 0 && bannerAt > 0 && maskAt >= bannerAt - 200,
            "The banner that holds the address is masked for session recording.");
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task APublicPage_ThatShowsTheClaimBanner_LoadsNoThirdPartyScript(string source)
    {
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Account/SignInAgain.cshtml", (object?)null, "/guidance/exclusions",
            siteAssetContent: SiteAssetsOn, configureServices: PublicLayoutServices, beforeRender: WithSession(Source(source)));

        AssertBannerIsMasked(html);
        AssertNoThirdPartyScripts(html);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task AnAdminPage_ThatShowsTheClaimBanner_LoadsNoThirdPartyScript(string source)
    {
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Admin/Index.cshtml", new AdminLandingViewModel(), "/admin",
            siteAssetContent: SiteAssetsOn, beforeRender: Source(source));

        AssertBannerIsMasked(html);
        AssertNoThirdPartyScripts(html);
    }

    // A token URL that no route matches (a mangled link, or an extra path segment) is re-executed
    // to the 404 page, and an exception on a token page is re-executed to the error page. The
    // request path is then the 404 or error page, but the address bar still holds the token.
    public static TheoryData<string, string> ReExecutedTokenPaths => new()
    {
        { "not-found", "/notifications/preferences/a-live-token/x" },
        { "not-found", "//notifications/unsubscribe/a-live-token" },
        { "error", "/notifications/unsubscribe/a-live-token" },
        { "error", "/notifications/signup/confirm/a-live-token" },
    };

    private static Func<HttpContext, ITempDataDictionary, Task> ReExecutedFrom(string kind, string originalPath) =>
        WithSession((context, _) =>
        {
            if (kind == "not-found")
            {
                context.Features.Set<Microsoft.AspNetCore.Diagnostics.IStatusCodeReExecuteFeature>(
                    new Microsoft.AspNetCore.Diagnostics.StatusCodeReExecuteFeature
                    {
                        OriginalPath = originalPath, OriginalPathBase = ""
                    });
            }
            else
            {
                context.Features.Set<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>(
                    new Microsoft.AspNetCore.Diagnostics.ExceptionHandlerFeature
                    {
                        Path = originalPath, Error = new InvalidOperationException("database blip")
                    });
            }
            return Task.CompletedTask;
        });

    private static Task<string> RenderReExecuted(string kind, string originalPath) => kind == "not-found"
        ? AdminPageRenderer.RenderAsync(
            "/Views/Home/NotFound.cshtml", (object?)null, "/Home/NotFound",
            siteAssetContent: SiteAssetsOn, configureServices: PublicLayoutServices,
            beforeRender: ReExecutedFrom(kind, originalPath))
        : AdminPageRenderer.RenderAsync(
            "/Views/Shared/Error.cshtml", new DfE.CheckPerformanceData.Web.Models.ErrorViewModel(), "/Home/Error",
            siteAssetContent: SiteAssetsOn, configureServices: PublicLayoutServices,
            beforeRender: ReExecutedFrom(kind, originalPath));

    [Theory]
    [MemberData(nameof(ReExecutedTokenPaths))]
    public async Task AnErrorPage_ReExecutedFromATokenPath_LoadsNoThirdPartyScript(string kind, string originalPath)
    {
        var html = await RenderReExecuted(kind, originalPath);

        AssertNoThirdPartyScripts(html);
    }

    [Theory]
    [InlineData("not-found")]
    [InlineData("error")]
    public async Task AnErrorPage_ReExecutedFromAnOrdinaryPath_StillLoadsTheScripts(string kind)
    {
        // The case above only means something if the token path is what switches the scripts off.
        var html = await RenderReExecuted(kind, "/guidance/no-such-page");

        Assert.Contains("googletagmanager", html);
        Assert.Contains("/cms/custom.js", html);
    }

    [Fact]
    public async Task APublicPage_WithNoNotice_StillLoadsTheScripts()
    {
        // The case above only means something if the notice is what switches the scripts off.
        var html = await AdminPageRenderer.RenderAsync(
            "/Views/Account/SignInAgain.cshtml", (object?)null, "/guidance/exclusions",
            siteAssetContent: SiteAssetsOn, configureServices: PublicLayoutServices, beforeRender: WithSession());

        Assert.Contains("clarity.ms", html);
        Assert.Contains("googletagmanager", html);
        Assert.Contains("/cms/custom.js", html);
    }
}
