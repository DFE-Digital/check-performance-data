using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Diagnostics;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Filters;

/// <summary>
/// Handles a failed antiforgery check from <c>[ValidateAntiForgeryToken]</c>.
///
/// The framework writes the cause at Information, which the production log level drops, and returns
/// a bare 400 that the status code page shows as "Page not found". This filter logs the failure at
/// Warning and shows a page that tells the user to go back and try again.
///
/// The log has the method, the path and the DfE Sign-in user id. It records only whether the
/// cookie and the request token are present, never their values. The framework's own message can
/// contain the user's name, so this filter does not log it.
///
/// It is an always-run result filter because the antiforgery filter is an authorization filter.
/// A result that an authorization filter sets skips the ordinary result filters.
/// </summary>
public sealed class AntiforgeryFailureFilter(
    ILogger<AntiforgeryFailureFilter> logger,
    IOptions<AntiforgeryOptions> antiforgeryOptions) : IAsyncAlwaysRunResultFilter
{
    public const string ViewName = "~/Views/Shared/AntiforgeryFailure.cshtml";

    public static readonly EventId AntiforgeryValidationFailed = new(4003, nameof(AntiforgeryValidationFailed));

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is IAntiforgeryValidationFailedResult)
        {
            var http = context.HttpContext;
            var options = antiforgeryOptions.Value;

            var cookiePresent = options.Cookie.Name is { } cookieName && http.Request.Cookies.ContainsKey(cookieName);
            var requestTokenPresent = await HasRequestTokenAsync(http.Request, options);

            logger.LogWarning(AntiforgeryValidationFailed,
                "Antiforgery validation failed for {RequestMethod} {RequestPath}. User {UserId}. Cookie present {CookiePresent}. Request token present {RequestTokenPresent}.",
                http.Request.Method,
                QueryRedaction.RedactPath(http.Request.Path.Value),
                RequestLogEnrichment.UserId(http) ?? "(not signed in)",
                cookiePresent,
                requestTokenPresent);

            http.Response.NoStore();
            context.Result = new ViewResult
            {
                ViewName = ViewName,
                StatusCode = StatusCodes.Status400BadRequest,
                ViewData = new ViewDataDictionary<AntiforgeryFailureViewModel>(
                    new EmptyModelMetadataProvider(), context.ModelState)
                {
                    Model = new AntiforgeryFailureViewModel(ReturnUrl(http.Request)),
                },
            };
        }

        await next();
    }

    // Returns "unknown" when the form cannot be read, for example a body over the size limit or a
    // client that disconnects. The antiforgery check fails for the same reason, and the form
    // feature keeps the failed read, so a second read throws again.
    private static async Task<string> HasRequestTokenAsync(HttpRequest request, AntiforgeryOptions options)
    {
        if (options.HeaderName is { } header && request.Headers.ContainsKey(header)) return bool.TrueString;
        if (!request.HasFormContentType) return bool.FalseString;

        try
        {
            var form = await request.ReadFormAsync();
            return form.ContainsKey(options.FormFieldName).ToString();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return "unknown";
        }
    }

    // The page that held the form, from the Referer. Only a same-site address is used, so the link
    // cannot send the user to another site. The start page is the fallback.
    private static string ReturnUrl(HttpRequest request)
    {
        if (Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
            && string.Equals(referer.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
            && LocalUrl.SafeOrNull(referer.PathAndQuery) is { } local)
        {
            return local;
        }

        return "/";
    }
}
