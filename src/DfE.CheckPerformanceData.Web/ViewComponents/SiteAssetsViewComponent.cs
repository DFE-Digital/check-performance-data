using DfE.CheckPerformanceData.Application.SiteAssets;
using DfE.CheckPerformanceData.Web.Analytics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

// The links to the site-wide custom CSS and JavaScript, or nothing at all where they must not apply.
public sealed record SiteAssetLinks(string? CssUrl, string? JsUrl)
{
    public static readonly SiteAssetLinks None = new(null, null);

    // The page that edits the assets never loads them, so a broken script or rule cannot stop an
    // administrator reaching the page that fixes it. Anywhere else, ?siteAssets=off loads the page
    // without them for that request.
    public const string EditorPath = "/admin/site-assets";

    public static SiteAssetLinks For(
        SiteAssetContent content, PathString path, QueryString query, bool scriptsSuppressed = false)
    {
        if (path.StartsWithSegments(EditorPath, StringComparison.OrdinalIgnoreCase))
            return None;

        if (Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query.Value).TryGetValue("siteAssets", out var mode)
            && string.Equals(mode.ToString(), "off", StringComparison.OrdinalIgnoreCase))
            return None;

        // Custom JavaScript can read everything on the page, so it stays off wherever the tag manager
        // and session recording are kept off because the page shows personal data. The same rule
        // decides both, so they cannot drift. Custom CSS cannot read the page and still loads.
        // The caller can also turn scripts off for one response (see ThirdPartyScripts).
        var runsScripts = !scriptsSuppressed && !QueryRedaction.SuppressesThirdPartyAnalytics(path.Value);

        return new SiteAssetLinks(
            content.ServesCss ? Url("/cms/custom.css", content.CssVersion) : null,
            content.ServesJs && runsScripts ? Url("/cms/custom.js", content.JsVersion) : null);
    }

    // Content saved before save times were kept has no version, so it is linked without one and
    // always revalidated until its next save.
    private static string Url(string path, string version) =>
        version.Length == 0 ? path : $"{path}?v={version}";
}

public sealed class SiteAssetsViewComponent(ISiteAssetService assets) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var links = SiteAssetLinks.For(
            await assets.GetAsync(), HttpContext.Request.Path, HttpContext.Request.QueryString,
            ThirdPartyScripts.Suppressed(HttpContext, TempData));
        return View(links);
    }
}
