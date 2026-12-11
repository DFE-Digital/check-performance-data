using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The Contact Us wayfinder is a placeholder entry point: it validates only the enquiry type, saves
// nothing, and emits a custom analytics event + an activity log line. [AllowAnonymous] because the
// app's global fallback policy requires authentication; anonymous users need this channel too.
[AllowAnonymous]
public sealed class ContactController(
    IAnalyticsService analytics,
    ICurrentUserService currentUser,
    IContentBlockService contentBlocks,
    IOptions<FeedbackSurveySettings> feedbackSurvey,
    ILogger<ContactController> logger) : Controller
{
    private const string HighlightBlockKey = "contact-highlight";
    private const string GuidanceLanding = "/guidance";

    [HttpGet("/contact")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? returnUrl)
    {
        // The form shows the sender's name and email address, so it must not stay in a shared cache.
        Response.NoStore();

        var vm = await BuildViewModelAsync();
        vm.ReturnUrl = ResolveOpenerReturnUrl(returnUrl);
        return View(vm);
    }

    // The Beta phase-banner "feedback" link routes through here so we can record the
    // click server-side before handing off to the feedback survey, an external Microsoft
    // Forms page that the anchor opens in a new tab. page_path is the referer's path only —
    // never its query string, which may carry a search term.
    [HttpGet("/feedback-link")]
    public async Task<IActionResult> FeedbackLink()
    {
        var pagePath = RefererPagePath.From(Request);

        await analytics.TrackSafeAsync(new FeedbackClickedEvent { PagePath = pagePath }, HttpContext.RequestAborted);

        // The survey host has no need to know which page of this service the user was on. A
        // Referrer-Policy on a redirect response governs the redirected request, so this strips
        // the referrer from the hop to the survey without touching the same-origin hop that
        // RefererPagePath has already read. Assignment, not Append: SecurityHeadersMiddleware
        // has already set strict-origin-when-cross-origin on this response.
        Response.Headers["Referrer-Policy"] = "no-referrer";

        // Redirect, not LocalRedirect: the target is an absolute external URL.
        return Redirect(feedbackSurvey.Value.Url);
    }

    [HttpPost("/contact")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Submit(ContactViewModel form)
    {
        // The form shows the sender's name and email address, so it must not stay in a shared cache.
        Response.NoStore();

        var isAuthenticated = User.Identity?.IsAuthenticated == true;

        if (!ContactEnquiryTypes.IsValidFor(form.EnquiryType, isAuthenticated))
        {
            ModelState.AddModelError(nameof(ContactViewModel.EnquiryType), "Select what you need help with");
            await analytics.TrackSafeAsync(new ValidationErrorEvent
            {
                ErrorCount = 1,
                ErrorCodes = [ValidationErrorCoding.NoSelection],
                ErrorFields = [nameof(ContactViewModel.EnquiryType)],
            });

            var redisplay = await BuildViewModelAsync();
            redisplay.ReturnUrl = LocalUrl.SafeOrNull(form.ReturnUrl);
            redisplay.EnquiryType = form.EnquiryType;
            redisplay.Name = form.Name;
            redisplay.Email = form.Email;
            redisplay.School = form.School;
            redisplay.Details = form.Details;
            return View("Index", redisplay);
        }

        await analytics.TrackSafeAsync(new ContactUsSubmittedEvent
        {
            EnquiryType = form.EnquiryType!,
            IsAuthenticated = isAuthenticated,
        });

        // Audit logging of the activity only — never the name/email/school/message inputs.
        logger.LogInformation(
            "Contact Us submitted. Authenticated={IsAuthenticated} Laestab={Laestab} EnquiryType={EnquiryType}",
            isAuthenticated,
            isAuthenticated ? currentUser.OrganisationLaestab : string.Empty,
            form.EnquiryType);

        TempData["ContactUsSubmitted"] = true;
        return Redirect(ResolveExitTarget(form.ReturnUrl));
    }

    private async Task<ContactViewModel> BuildViewModelAsync()
    {
        var isAuthenticated = User.Identity?.IsAuthenticated == true;
        var highlight = await contentBlocks.GetByKeyAsync(HighlightBlockKey);
        var vm = new ContactViewModel
        {
            IsAuthenticated = isAuthenticated,
            EnquiryOptions = ContactEnquiryTypes.ForAudience(isAuthenticated),
            HasHighlightContent = !string.IsNullOrWhiteSpace(highlight?.Value),
        };
        if (isAuthenticated)
        {
            vm.OrganisationName = currentUser.OrganisationName;
            vm.OrganisationLaestab = currentUser.OrganisationLaestab;
        }
        return vm;
    }

    // Capture the opener at GET time: the returnUrl param, else the same-origin GET Referer (the
    // linking page). Any /contact* path is excluded so the exit never loops back to the form.
    private string? ResolveOpenerReturnUrl(string? returnUrlParam)
    {
        var fromParam = LocalUrl.SafeOrNull(returnUrlParam);
        if (fromParam is not null && !IsContactPath(fromParam)) return fromParam;

        var referer = Request.Headers.Referer.ToString();
        if (!string.IsNullOrEmpty(referer)
            && Uri.TryCreate(referer, UriKind.Absolute, out var uri)
            && string.Equals(uri.Authority, Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            var local = LocalUrl.SafeOrNull(uri.PathAndQuery);
            if (local is not null && !IsContactPath(local)) return local;
        }
        return null;
    }

    private static string ResolveExitTarget(string? returnUrl)
    {
        var safe = LocalUrl.SafeOrNull(returnUrl);
        return safe is not null && !IsContactPath(safe) ? safe : GuidanceLanding;
    }

    private static bool IsContactPath(string path) =>
        path.Equals("/contact", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/contact/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/contact?", StringComparison.OrdinalIgnoreCase);
}
