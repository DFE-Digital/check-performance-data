using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Authentication;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.NotifySettings;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Lets a developer replace the impersonated user's synthetic address with their own, so the emails
// that user is sent ("Send a test to me", page-change emails, list confirmations) reach an inbox
// they can read. Held per browser in a cookie, because review apps are shared and one tester's
// address must not become everyone's. Exists only where dev impersonation does, never in Production.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class DevImpersonationEmailController(
    IConfiguration configuration,
    IHostEnvironment environment,
    ISubscriberReconciler reconciler,
    ILogger<DevImpersonationEmailController> logger) : Controller
{
    private const string FormPath = "/admin/notifications/settings/impersonation-email";
    private const string SettingsPath = "/admin/notifications/settings";

    private bool IsAvailable => DevImpersonationAvailability.IsEnabled(configuration, environment);

    /// <summary>The synthetic address of the role this browser is impersonating, which it uses with no replacement set.</summary>
    public static string DefaultEmailFor(HttpRequest request) =>
        DevImpersonationTicketBuilder.SyntheticEmailFor(request.Cookies[DevImpersonationConstants.CookieName]);

    /// <summary>The replacement address this browser has set, or null when it uses the synthetic one.</summary>
    public static string? ReadReplacement(HttpRequest request) =>
        request.Cookies.TryGetValue(DevImpersonationConstants.EmailCookieName, out var value)
        && EmailAddressNormaliser.TryNormalise(value, out var normalised)
            ? normalised
            : null;

    [HttpGet(FormPath)]
    [RequiresNoStore]
    public IActionResult Index()
    {
        // The form shows the replacement email address, so it must not stay in a shared cache.
        Response.NoStore();

        if (!IsAvailable) return NotFound();

        var replacement = ReadReplacement(Request);
        return View(new DevImpersonationEmailViewModel { Email = replacement, HasReplacement = replacement is not null, DefaultEmail = DefaultEmailFor(Request) });
    }

    [HttpPost(FormPath)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Save(string? email, CancellationToken cancellationToken)
    {
        // The re-render after a bad address shows what was typed.
        Response.NoStore();

        if (!IsAvailable) return NotFound();

        if (!EmailAddressNormaliser.TryNormalise(email, out var normalised))
        {
            return View(nameof(Index), new DevImpersonationEmailViewModel
            {
                Email = email,
                HasReplacement = ReadReplacement(Request) is not null,
                DefaultEmail = DefaultEmailFor(Request),
                ErrorMessage = string.IsNullOrWhiteSpace(email)
                    ? "Enter an email address"
                    : "Enter an email address in the correct format, like name@example.com"
            });
        }

        Response.Cookies.Append(DevImpersonationConstants.EmailCookieName, normalised, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = Request.IsHttps,
            // A preference rather than a session: it outlives the impersonation cookie's working
            // day, so a developer sets it once per browser.
            MaxAge = TimeSpan.FromDays(365)
        });
        await MoveSubscriberAsync(normalised, cancellationToken);

        Banner($"Impersonated sessions in this browser now use {normalised}");
        return Redirect(SettingsPath);
    }

    [HttpPost(FormPath + "/remove")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Remove(CancellationToken cancellationToken)
    {
        // The redirect banner names the address in use, so it must not stay in a shared cache.
        Response.NoStore();

        if (!IsAvailable) return NotFound();

        Response.Cookies.Delete(DevImpersonationConstants.EmailCookieName);
        var defaultEmail = DefaultEmailFor(Request);
        await MoveSubscriberAsync(defaultEmail, cancellationToken);

        Banner($"Impersonated sessions in this browser now use {defaultEmail}");
        return Redirect(SettingsPath);
    }

    // A signed-in subscriber's stored address only moves at sign-in, and an impersonated session
    // never signs in, so the move is made here through the same reconciler. Without it, emails for
    // pages already followed would keep going to the old address. Only for the synthetic user: a
    // real DfE Sign-in session keeps its own address. Every impersonated session shares one subject,
    // so on a shared review app this moves that role's one subscriber for everyone using it, which is the dev-only
    // cost of a synthetic user per role.
    private async Task MoveSubscriberAsync(string email, CancellationToken cancellationToken)
    {
        if (User.Identity?.AuthenticationType != DevImpersonationConstants.Scheme) return;

        var subject = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return;

        try
        {
            var outcome = await reconciler.ReconcileAsync(new SubscriberIdentity
            {
                UserSub = subject,
                Email = email,
                DisplayName = User.FindFirst(ClaimTypes.Name)?.Value,
                OrganisationName = User.FindFirst("organisation_name")?.Value,
                Ukprn = User.FindFirst("ukprn")?.Value,
                OrganisationUrn = User.FindFirst("organisation_urn")?.Value,
                OrganisationLaestab = User.FindFirst("organisation_laestab")?.Value,
                OrganisationTypeId = User.FindFirst("organisation_type_id")?.Value
            }, cancellationToken);

            // The move is the dev stand-in for a sign-in, so it tells the person the same way.
            DfE.CheckPerformanceData.Infrastructure.Authentication.SubscriberClaimNotice.Remember(TempData, outcome, email);
        }
        catch (Exception ex)
        {
            // The cookie is already set, and that is what new subscriptions and test sends read.
            // The exception is not logged whole: its message can hold the address.
            logger.LogWarning(
                "Failed to move the impersonated subscriber onto the replacement address. {ExceptionType}: {Error}",
                ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    private void Banner(string heading)
    {
        TempData[NotifySettingsController.BannerHeadingKey] = heading;
        TempData[NotifySettingsController.BannerIsSuccessKey] = true;
    }
}
