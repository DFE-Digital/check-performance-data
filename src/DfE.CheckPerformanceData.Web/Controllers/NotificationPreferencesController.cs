using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The signed-in page where someone sees and changes everything they have signed up for: how often
// emails come, the lists they are on, and "stop all emails". Every action reads the subscriber from
// the caller's own subject claim, and every POST redirects with 303.
[Route("/notifications")]
public sealed class NotificationPreferencesController(
    ISubscriptionService subscriptions,
    ICurrentUserService currentUser,
    IDigestSendTimeTextProvider sendTime) : NotificationControllerBase
{
    /// <summary>The controller name that <c>RedirectToAction</c> takes.</summary>
    public const string Name = "NotificationPreferences";

    // ── Preferences ─────────────────────────────────────────────────────────

    [HttpGet("")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        // The page shows the address and everything it follows, so it must not stay in a shared cache.
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var preferences = await subscriptions.GetPreferencesAsync(userSub, cancellationToken);
        return View("~/Views/Notifications/Index.cshtml", new NotificationPreferencesViewModel
        {
            Preferences = preferences,
            Email = currentUser.Email,
            SendTime = await sendTime.GetAsync()
        });
    }

    // ── How often ───────────────────────────────────────────────────────────

    [HttpPost("how-often")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> SetCadence(string cadence, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        if (await subscriptions.SetCadenceAsync(userSub, cadence, cancellationToken))
            TempData["NotificationBanner"] = CadenceSavedBanner;
        return SeeOtherToPreferences();
    }

    [HttpPost("list/leave")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> LeaveList(string listKey, string? returnPath, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await subscriptions.LeaveListAsync(userSub, listKey, cancellationToken);

        TempData["NotificationBanner"] = "You have been removed from the mailing list.";
        return RedirectToLocal(returnPath);
    }

    // ── Stop everything ─────────────────────────────────────────────────────

    /// <summary>
    /// The confirmation step for "stop all emails". A page rather than a dialog: the GOV.UK Design
    /// System has no modal component, and an irreversible-feeling action deserves a page's worth of
    /// space to say what it will do.
    /// </summary>
    [HttpGet("stop-all")]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmStopAll(CancellationToken cancellationToken)
    {
        // The page shows the address and everything it follows, so it must not stay in a shared cache.
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var preferences = await subscriptions.GetPreferencesAsync(userSub, cancellationToken);
        return View("~/Views/Notifications/StopAll.cshtml", new NotificationPreferencesViewModel
        {
            Preferences = preferences,
            Email = currentUser.Email,
            SendTime = await sendTime.GetAsync()
        });
    }

    [HttpPost("stop-all")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> StopAll(CancellationToken cancellationToken)
    {
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var removed = await subscriptions.UnsubscribeFromEverythingAsync(userSub, cancellationToken);

        TempData["NotificationBanner"] = removed == 0
            ? "You were not signed up to anything."
            : "You have been unsubscribed from everything.";
        return SeeOtherToPreferences();
    }
}
