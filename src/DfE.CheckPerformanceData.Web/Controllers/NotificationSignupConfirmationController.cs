using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Where the link in a sign-up confirmation email lands, for a mailing list or a page follow.
// Nothing is stored until the person posts the form on that page.
[Route("/notifications")]
public sealed class NotificationSignupConfirmationController(
    IOpenSignupService openSignup,
    IDataProtectionProvider dataProtection) : NotificationControllerBase
{
    // The purpose string is a constant, so the protector is created once per controller instance.
    private readonly IDataProtector _manageTokenProtector = dataProtection.CreateProtector(ManageTokenPurpose);

    /// <summary>
    /// Where a confirmation link lands. A GET that only reads: nothing is stored until the person
    /// reviews the page and posts the form below, which is also their chance to edit or clear
    /// whatever name they typed at signup before it is ever stored against the membership.
    /// </summary>
    [HttpGet("confirm/{token}")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmSignup(string token, CancellationToken cancellationToken)
    {
        // The page carries the live sign-up token in its form and any names typed at signup.
        Response.NoStore();

        var preview = await openSignup.PreviewConfirmAsync(token, cancellationToken);

        return View("~/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
        {
            Token = token,
            Valid = preview is not null,
            ListName = preview?.ListName,
            ForPage = preview?.PageNodeId is not null,
            NameCollection = preview?.NameCollection ?? NameCollection.None,
            FirstName = preview?.FirstName,
            LastName = preview?.LastName
        });
    }

    [HttpPost("confirm/{token}")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> DoConfirmSignup(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken)
    {
        // The invalid-name re-render shows the token again with the names just typed.
        Response.NoStore();

        var outcome = await openSignup.ConfirmAsync(token, firstName, lastName, cancellationToken);

        if (outcome.Result == ConfirmSignupResult.InvalidName)
        {
            // The token is still live — re-show the same page with the entered values and the
            // field errors, rather than losing the link over a typo.
            var preview = await openSignup.PreviewConfirmAsync(token, cancellationToken);
            return View("~/Views/Notifications/ConfirmSignup.cshtml", new ConfirmSignupViewModel
            {
                Token = token,
                Valid = preview is not null,
                ListName = preview?.ListName,
                ForPage = preview?.PageNodeId is not null,
                NameCollection = preview?.NameCollection ?? NameCollection.None,
                FirstName = firstName,
                LastName = lastName,
                NameErrors = outcome.NameErrors
            });
        }

        // A redirect rather than rendering directly: this POST has just spent a single-use token,
        // so a refresh of the response page must not replay it. TempData survives exactly the one
        // redirect that follows.
        TempData["ConfirmedListName"] = outcome.List?.Name ?? outcome.Page?.Title;
        TempData["ConfirmedPagePath"] = outcome.Page is { } page ? "/" + page.Path.TrimStart('/') : null;
        // TempData is kept in the session store in the database. The preferences token is a live
        // credential, so it goes there only in protected form.
        TempData[ConfirmedManageTokenKey] = outcome.ManageToken is { } manage ? _manageTokenProtector.Protect(manage) : null;
        TempData["ConfirmedSuccess"] = outcome.Result == ConfirmSignupResult.Confirmed;
        return new SeeOtherRedirectResult("/notifications/confirmed");
    }

    [HttpGet("confirmed")]
    [AllowAnonymous]
    [RequiresNoStore]
    public IActionResult SignupConfirmed()
    {
        // The page can show the live preferences link, so it must not stay in a shared cache.
        Response.NoStore();

        // Reached only by the redirect above; TempData carries nothing for a direct visit, which
        // renders the same "no longer valid" state as a spent or unknown token — nobody without a
        // real outcome to show is telling this page apart from any other refused link.
        var pagePath = TempData["ConfirmedPagePath"] as string;
        return View("~/Views/Notifications/SignupConfirmed.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty,
            ListName = TempData["ConfirmedListName"] as string,
            PagePath = pagePath,
            ForPage = pagePath is not null,
            ManagePath = UnprotectManageToken(TempData[ConfirmedManageTokenKey] as string) is { } manage
                ? EmailLinkRedaction.PreferencesPath(manage)
                : null,
            Confirmed = TempData["ConfirmedSuccess"] as bool? ?? false
        });
    }

    private const string ConfirmedManageTokenKey = "ConfirmedManageToken";
    private const string ManageTokenPurpose = "Notifications.ConfirmedManageToken";

    // A value that cannot be read (changed, from an old key, or empty) shows no link rather than
    // failing the page: the person still has the link in their email.
    private string? UnprotectManageToken(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            return _manageTokenProtector.Unprotect(stored);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
