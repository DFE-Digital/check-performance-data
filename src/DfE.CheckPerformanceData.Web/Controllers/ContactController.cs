using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

/// <summary>
/// The Contact us form. A valid submission creates a Zendesk ticket at once. The form is public:
/// <c>[AllowAnonymous]</c> because the fallback policy requires a signed-in user, and a user who
/// cannot sign in needs this form too. The form definition, the rules and the sending are in
/// Application (<see cref="ContactFormEvaluator"/>, <see cref="IContactSubmissionService"/>).
/// </summary>
[AllowAnonymous]
public sealed class ContactController(
    IContactFormDefinitionSource definitionSource,
    IContactSubmissionService submissionService,
    IOptions<ContactFormSettings> contactSettings,
    IAnalyticsService analytics,
    ICurrentUserService currentUser,
    IContentBlockService contentBlocks,
    IOptions<FeedbackSurveySettings> feedbackSurvey,
    ILogger<ContactController> logger) : Controller
{
    private const string HighlightBlockKey = "contact-highlight";
    private const string SentKey = "ContactSent";
    private const string TicketIdKey = "ContactTicketId";
    private const string ReturnUrlField = "ReturnUrl";

    // The files and the fields together. ContactFormSettings limits the files to less than this.
    private const long MaxRequestBytes = 60L * 1024 * 1024;

    [HttpGet("/contact")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? returnUrl)
    {
        Response.NoStore();

        var isSignedIn = IsSignedIn;
        var definition = definitionSource.Get();
        var values = isSignedIn
            ? ContactFormPrefill.Values(definition, PrefillSource())
            : new Dictionary<string, string[]>();

        var vm = await BuildViewModelAsync(definition, values, [], isSignedIn);
        vm.ReturnUrl = ResolveOpenerReturnUrl(returnUrl);
        return View(vm);
    }

    [HttpPost("/contact")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(ContactFormSettings.RateLimitPolicy)]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [RequiresNoStore]
    public async Task<IActionResult> Submit(CancellationToken cancellationToken)
    {
        Response.NoStore();

        var form = await Request.ReadFormAsync(cancellationToken);

        if (!string.IsNullOrEmpty(form[ContactFormViewModel.HoneypotField]))
        {
            // A security event: who and where, never a field value.
            logger.LogWarning(
                "Security: Contact us honeypot rejected a submission. No ticket created. ClientIp={ClientIp}",
                HttpContext.Connection.RemoteIpAddress?.ToString());
            return SentRedirect(ticketId: null);
        }

        var isSignedIn = IsSignedIn;
        var definition = definitionSource.Get();
        var input = form.Keys.ToDictionary(
            k => k, k => form[k].Select(v => v ?? string.Empty).ToArray(), StringComparer.Ordinal);

        var result = ContactFormEvaluator.Evaluate(definition, input, isSignedIn);
        var attachments = await ReadAttachmentsAsync(form.Files, cancellationToken);
        var fileError = ContactAttachmentValidator.Validate(attachments, contactSettings.Value);

        var errors = result.Errors.ToList();
        if (fileError is not null)
            errors.Add(new ContactFormError(ContactFormViewModel.AttachmentsField, fileError));

        if (errors.Count > 0 || result.Submission is null)
        {
            foreach (var error in errors)
                ModelState.AddModelError(error.FieldId, error.Message);

            var redisplay = await BuildViewModelAsync(definition, input, errors, isSignedIn);
            redisplay.ReturnUrl = LocalUrl.SafeOrNull(form[ReturnUrlField]);
            return View("Index", redisplay);
        }

        var sent = await submissionService.SendAsync(result.Submission, attachments, cancellationToken);

        await analytics.TrackSafeAsync(new ContactUsSubmittedEvent
        {
            EnquiryType = result.Submission.QueryType ?? string.Empty,
            IsAuthenticated = isSignedIn,
        });

        return SentRedirect(sent.TicketId);
    }

    [HttpGet("/contact/sent")]
    [RequiresNoStore]
    public IActionResult Sent()
    {
        Response.NoStore();

        if (TempData[SentKey] is not true)
            return Redirect("/contact");

        ViewData[TicketIdKey] = TempData[TicketIdKey] as string;
        return View();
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

    private bool IsSignedIn => User.Identity?.IsAuthenticated == true;

    // The honeypot and a queued message both show the page with no reference number, so a bot
    // cannot see that it failed.
    private RedirectResult SentRedirect(long? ticketId)
    {
        TempData[SentKey] = true;
        if (ticketId is not null)
            TempData[TicketIdKey] = ticketId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Redirect("/contact/sent");
    }

    private Dictionary<ContactPrefill, string?> PrefillSource() => new()
    {
        [ContactPrefill.UserEmail] = currentUser.Email,
        [ContactPrefill.UserName] = currentUser.DisplayName,
        [ContactPrefill.OrganisationName] = currentUser.OrganisationName,
        [ContactPrefill.OrganisationUrn] = currentUser.OrganisationUrn,
        [ContactPrefill.OrganisationLaestab] = currentUser.OrganisationLaestab,
    };

    private static async Task<List<ContactAttachment>> ReadAttachmentsAsync(
        IFormFileCollection files, CancellationToken cancellationToken)
    {
        var attachments = new List<ContactAttachment>();
        foreach (var file in files.GetFiles(ContactFormViewModel.AttachmentsField))
        {
            // A file input with no file selected posts one empty part with no name.
            if (file.Length == 0 && string.IsNullOrEmpty(file.FileName))
                continue;

            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            attachments.Add(new ContactAttachment(ContactAttachmentValidator.SafeFileName(file.FileName), stream.ToArray()));
        }
        return attachments;
    }

    private async Task<ContactFormViewModel> BuildViewModelAsync(
        ContactFormDefinition definition,
        IReadOnlyDictionary<string, string[]> values,
        IReadOnlyList<ContactFormError> errors,
        bool isSignedIn)
    {
        var highlight = await contentBlocks.GetByKeyAsync(HighlightBlockKey);
        var settings = contactSettings.Value;
        return new ContactFormViewModel
        {
            Definition = definition,
            Values = values,
            Errors = errors,
            IsSignedIn = isSignedIn,
            HasHighlightContent = !string.IsNullOrWhiteSpace(highlight?.Value),
            MaxFiles = settings.MaxFiles,
            MaxFileBytes = settings.MaxFileBytes,
            AllowedExtensions = settings.AllowedExtensions,
        };
    }

    // Capture the opener at GET time: the returnUrl param, else the same-origin GET Referer (the
    // linking page). Any /contact* path is excluded so the Back link never loops to the form.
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

    private static bool IsContactPath(string path) =>
        path.Equals("/contact", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/contact/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/contact?", StringComparison.OrdinalIgnoreCase);
}
