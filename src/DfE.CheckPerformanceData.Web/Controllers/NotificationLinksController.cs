using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The pages that the links in an email open with no sign-in: one-click unsubscribe, the
// preferences page for a token, and the page that the links of a preview email lead to.
[Route("/notifications")]
public sealed class NotificationLinksController(
    ISubscriberTokenService tokens,
    ITokenPreferencesService tokenPreferences,
    IDigestSendTimeTextProvider sendTime) : NotificationControllerBase
{
    // ── One-click unsubscribe (RFC 8058) ────────────────────────────────────
    //
    // These two need no sign-in and no cookie. The one-click POST is the only notification POST
    // that takes no antiforgery token. RFC 8058 requires this, so it is not an oversight. Outside
    // notifications, the development tools also take POSTs without a token, and production turns
    // them off.
    //
    // The URL goes in the List-Unsubscribe header. RFC 8058 says a mail provider acting on it must
    // not be expected to hold a session, follow a redirect chain, or render a confirmation. Anything
    // we demanded beyond the token would simply make the button fail silently in Gmail and Outlook.
    //
    // What makes that safe is the token: 256 bits, stored only as a hash, scoped to one subscriber
    // and one target, and capable of exactly one thing — removing a subscription. It cannot read an
    // address, reveal who the subscriber is, or change anything else.

    /// <summary>
    /// The human path. A person clicking the link in an email gets a page describing what they are
    /// about to stop, with a POST form — because a GET must not mutate when a human is driving, and
    /// mail clients and security scanners prefetch links.
    /// </summary>
    [HttpGet("unsubscribe/{token}")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmUnsubscribe(string token, CancellationToken cancellationToken)
    {
        // The page shows what the token unsubscribes from, and its URL holds the token, so it must
        // not stay in a shared cache.
        Response.NoStore();

        var described = await tokens.DescribeAsync(token, cancellationToken);

        // A used link counts as unknown too. The page says the link "has already been used or is no longer
        // valid", which is true for a used, unknown, revoked or expired one.
        var target = described is { AlreadyUnsubscribed: true } ? null : described;

        // Unknown, revoked, expired and used all render the same page. Distinguishing them would turn this
        // endpoint into an oracle for guessing valid tokens.
        return View("~/Views/Notifications/Unsubscribe.cshtml", new UnsubscribeViewModel
        {
            Token = token,
            Target = target
        });
    }

    /// <summary>
    /// The machine path, and the one the form above posts to. No antiforgery token: a mail provider
    /// firing a List-Unsubscribe POST has no session to carry one, and requiring it would break
    /// exactly the button this exists to support. The action reads only the token from the route.
    /// It ignores the body, so an empty POST and the RFC 8058 one-click body do the same thing.
    /// There is no confirmation step on this path.
    /// </summary>
    [HttpPost("unsubscribe/{token}")]
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Unsubscribe(string token, CancellationToken cancellationToken)
    {
        // The request URL holds the token, and the answer says whether it worked, so the answer
        // must not stay in a shared cache.
        Response.NoStore();

        var succeeded = await tokens.RedeemAsync(token, cancellationToken);

        // A token that was already used is a success: the subscription is gone, which is what was
        // asked for. A mail provider reads a non-2xx as a failure, so a repeat POST gets 200.
        // An unknown, revoked or expired token gets 404, so a mail client does not try again. The GET page
        // above stays uniform, but this POST answers 200 for a used token and 404 for the rest. That is
        // what RFC 8058 mail clients need, and a 256-bit token makes the difference harmless to an attacker.
        // The person who posts the form still sees the service page that says the link is not valid.
        var view = View("~/Views/Notifications/Unsubscribed.cshtml", new UnsubscribedViewModel
        {
            Succeeded = succeeded
        });
        if (!succeeded) view.StatusCode = StatusCodes.Status404NotFound;
        return view;
    }

    // ── Preferences by link ─────────────────────────────────────────────────
    //
    // For a subscriber with no DfE Sign-in account, who cannot open the signed-in page (NotificationPreferencesController). The
    // link in their emails is the only way in. The token names the subscriber; a page or list id in
    // the request only says which of that subscriber's own subscriptions to stop.

    [HttpGet("preferences/{token}")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> TokenPreferences(string token, CancellationToken cancellationToken)
    {
        // The page lists what one person follows, so it must not stay in a shared cache.
        Response.NoStore();

        // Unknown, revoked and expired links render the same page, so a guess cannot be told from a
        // link that stopped working.
        return View("~/Views/Notifications/TokenPreferences.cshtml", new TokenPreferencesViewModel
        {
            Token = token,
            Preferences = await tokenPreferences.GetAsync(token, cancellationToken),
            SendTime = await sendTime.GetAsync()
        });
    }

    [HttpPost("preferences/{token}/pages/{pageId:guid}/stop")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> StopPageFromPreferences(string token, Guid pageId, CancellationToken cancellationToken)
    {
        // The address names the token, and so does the redirect, so neither may stay in a shared cache.
        Response.NoStore();

        if (await tokenPreferences.StopPageAsync(token, pageId, cancellationToken))
            TempData["NotificationBanner"] = "You will no longer get emails about this page.";
        return SeeOtherToTokenPreferences(token);
    }

    [HttpPost("preferences/{token}/lists/{listId:guid}/leave")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> LeaveListFromPreferences(string token, Guid listId, CancellationToken cancellationToken)
    {
        // The address names the token, and so does the redirect, so neither may stay in a shared cache.
        Response.NoStore();

        if (await tokenPreferences.LeaveListAsync(token, listId, cancellationToken))
            TempData["NotificationBanner"] = "You have left the mailing list.";
        return SeeOtherToTokenPreferences(token);
    }

    [HttpPost("preferences/{token}/how-often")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> SetCadenceFromPreferences(string token, string cadence, CancellationToken cancellationToken)
    {
        // The address names the token, and so does the redirect, so neither may stay in a shared cache.
        Response.NoStore();

        if (await tokenPreferences.SetCadenceAsync(token, cadence, cancellationToken))
            TempData["NotificationBanner"] = CadenceSavedBanner;
        return SeeOtherToTokenPreferences(token);
    }

    [HttpGet("preview-link")]
    [AllowAnonymous]
    [RequiresNoStore]
    public IActionResult PreviewLink()
    {
        // Where the manage and unsubscribe links of a preview or test email lead. It has no token
        // and does nothing, so a preview cannot unsubscribe anyone. It shows no personal data. It
        // is no-store only because every action of this controller is, and the guard checks that.
        Response.NoStore();

        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        return View("~/Views/Notifications/PreviewLink.cshtml");
    }

    private static SeeOtherRedirectResult SeeOtherToTokenPreferences(string token) =>
        new("/notifications/preferences/" + Uri.EscapeDataString(token));
}
