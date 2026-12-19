using DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;
using DfE.CheckPerformanceData.Web.Analytics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Web.Middleware;

/// <summary>
/// Sets the response security headers, and refuses TRACE.
/// </summary>
/// <remarks>
/// The header set was already most of the way there — HSTS and a content-security policy were
/// in place — with a few gaps. (An earlier version of this remark said X-Frame-Options was set
/// too. It never was, by this app, and the policy carried no <c>frame-ancestors</c> either until
/// #610, so whether a page could be framed depended on whatever sat in front of the app.) These
/// headers only do anything if they are on
/// every response, so they belong in one middleware rather than spread across controllers where a
/// new endpoint silently misses them.
///
/// The content-security policy lives here. Its <c>script-src</c> now carries a fresh per-request
/// nonce and neither <c>'unsafe-inline'</c> nor <c>'unsafe-eval'</c> (#611). The nonce is minted
/// here - before MVC renders - and published in the header; the <see cref="TagHelpers.CspNonceTagHelper"/>
/// copies it onto every script the service emits. The existing host allow-list is kept as the
/// fallback for file loads; <c>'strict-dynamic'</c> is deliberately not used, so a script the
/// stamping helper did not see still loads from <c>'self'</c> rather than being blocked.
///
/// <c>Csp:ReportOnly</c> (default false) emits <c>Content-Security-Policy-Report-Only</c> outside
/// Production so a review app can observe violations before enforcement. It is ignored in
/// Production, so a bad environment variable cannot leave a deployed site unenforced.
///
/// It also hides every non-production environment from search engines (#444). The QA site was
/// ranking in the top Google results for the service: the anonymous pages are crawlable on any
/// host and nothing told a crawler to stay away. <c>X-Robots-Tag</c> is a header rather than a
/// meta tag because it covers static assets, PDFs and JSON as well as HTML, and it is the one
/// signal that gets a page already in the index removed. <c>robots.txt</c> (see
/// <c>RobotsController</c>) is the second layer, not a substitute: a crawler told not to fetch a
/// page never sees the noindex on it. Keyed on <c>!IsProduction()</c> rather than a list of
/// hidden names, so an environment nobody thought to list defaults to hidden.
/// </remarks>
public sealed class SecurityHeadersMiddleware(
    RequestDelegate next,
    IHostEnvironment environment,
    IConfiguration configuration)
{
    private const string MetadataAddressKey =
        $"{DfeSigninSettings.SectionName}:{nameof(DfeSigninSettings.MetadataAddress)}";

    // The rehearsal switch. Read as a string and parsed so the middleware needs no configuration
    // binder; a value that will not parse is treated as false (enforcing), the safe direction.
    private bool ReportOnly =>
        bool.TryParse(configuration["Csp:ReportOnly"], out var enabled) && enabled;

    private string BuildContentSecurityPolicy(string nonce) =>
        "default-src 'self'; " +
        $"script-src 'self' 'nonce-{nonce}' https://*.googletagmanager.com https://*.google-analytics.com https://*.analytics.google.com https://*.clarity.ms; " +
        "style-src 'self' 'unsafe-inline' https://*.googletagmanager.com https://fonts.googleapis.com; " +
        "img-src 'self' data: blob: https://*.googletagmanager.com https://*.google-analytics.com https://*.analytics.google.com https://*.clarity.ms https://fonts.gstatic.com; " +
        "font-src 'self' data: https://fonts.gstatic.com; " +
        "connect-src 'self' https://*.googletagmanager.com https://*.google-analytics.com https://*.analytics.google.com https://*.clarity.ms; " +
        "frame-src 'self' https://*.googletagmanager.com; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        // Which sites may put this service in a frame: this one only. frame-ancestors replaced
        // X-Frame-Options in current browsers. Our code has never set X-Frame-Options; the only
        // one the service sends is the SAMEORIGIN that ASP.NET Core's antiforgery adds to pages
        // that render a token, which agrees with this directive but leaves every other response
        // (and anything in front of the app: the AKS ingress, Front Door) uncovered — so without
        // this directive the clickjacking surface was whatever the platform happened to set
        // (#610). 'self' rather than 'none' so a same-origin frame stays possible.
        "frame-ancestors 'self'; " +
        FormAction(configuration[MetadataAddressKey]);

    // form-action also governs every redirect a form submission follows, not only the form's own
    // URL. A POST made after the sign-in has expired is answered with a 302 to DfE Sign-in; with
    // 'self' alone the browser cancelled that navigation and the page did nothing, with only a
    // console error to show for it. So the DfE Sign-in origin is allowed too, taken from the
    // metadata address each environment already sets (the authorize endpoint is on that host).
    // Missing or unusable configuration falls back to 'self': it may narrow the policy, never
    // widen it.
    private static string FormAction(string? metadataAddress) =>
        Uri.TryCreate(metadataAddress, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? $"form-action 'self' {uri.GetLeftPart(UriPartial.Authority)}"
            : "form-action 'self'";

    // The service asks for none of these. Denying them means an injected frame or script cannot
    // ask on its behalf either.
    private const string PermissionsPolicy =
        "camera=(), microphone=(), geolocation=(), payment=(), usb=(), magnetometer=(), gyroscope=()";

    public async Task InvokeAsync(HttpContext context)
    {
        // Refused before anything else runs: TRACE has no use in this service, and a method that
        // is going to be rejected should not first be routed, authorised and handled.
        if (HttpMethods.IsTrace(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        // Minted before MVC renders so the views can read it back, and published in the header the
        // TagHelper's attributes must match.
        var nonce = CspNonce.Create();
        context.Items[CspNonce.ItemKey] = nonce;

        // Assignment rather than Append: appending to a header something upstream already set
        // produces two of it, and a browser given two conflicting security headers is entitled to
        // pick the one we did not want.
        var cspHeader = ReportOnly && !environment.IsProduction()
            ? "Content-Security-Policy-Report-Only"
            : "Content-Security-Policy";
        Set(context, cspHeader, BuildContentSecurityPolicy(nonce));
        Set(context, "X-Content-Type-Options", "nosniff");

        // The default leaks the full same-origin URL — an address in a search query, a live
        // confirmation token — to whatever page is landed on next, because
        // strict-origin-when-cross-origin keeps path and query on same-origin navigation. A page
        // whose own query or path must never reach analytics must not hand it out on the way off
        // it either. An error page re-executed from such a page counts as that page.
        Set(context, "Referrer-Policy",
            QueryRedaction.SuppressesThirdPartyAnalytics(context)
                ? "no-referrer"
                : "strict-origin-when-cross-origin");

        Set(context, "Permissions-Policy", PermissionsPolicy);

        if (!environment.IsProduction())
        {
            Set(context, "X-Robots-Tag", "noindex, nofollow");
        }

        await next(context);
    }

    private static void Set(HttpContext context, string name, string value) =>
        context.Response.Headers[name] = value;
}
