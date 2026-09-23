using System.Security.Claims;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The visitor-facing side of email notifications: the endpoints the subscribe widget posts to, and
// the page where someone can see and undo everything they have signed up for.
//
// Two rules shape the whole controller:
//
//   - Subscriptions are always resolved from the caller's OWN subject claim. No action takes a
//     subscriber id, a user id or an email address from the request. There is therefore no
//     parameter an attacker could change to read or alter somebody else's subscriptions.
//   - Every mutation redirects (303) rather than rendering. These are POST endpoints reached from
//     a content page, and a rendered response would leave the browser able to replay the POST on
//     refresh.
[Route("/notifications")]
public sealed class NotificationsController : Controller
{
    private readonly ISubscriptionService _subscriptions;
    private readonly IPageNodeService _pageNodes;
    private readonly ICurrentUserService _currentUser;

    public NotificationsController(
        ISubscriptionService subscriptions,
        IPageNodeService pageNodes,
        ICurrentUserService currentUser)
    {
        _subscriptions = subscriptions;
        _pageNodes = pageNodes;
        _currentUser = currentUser;
    }

    // ── Preferences ─────────────────────────────────────────────────────────

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var preferences = await _subscriptions.GetPreferencesAsync(userSub, cancellationToken);
        return View("~/Views/Notifications/Index.cshtml", new NotificationPreferencesViewModel
        {
            Preferences = preferences,
            Email = _currentUser.Email
        });
    }

    // ── Page watching ───────────────────────────────────────────────────────

    [HttpPost("page/follow")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FollowPage(Guid pageNodeId, CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await _subscriptions.FollowPageAsync(await IdentityAsync(userSub), pageNodeId, cancellationToken);

        TempData["NotificationBanner"] = "You will get an email when this page changes.";
        return await RedirectToPageAsync(pageNodeId, cancellationToken);
    }

    [HttpPost("page/unfollow")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnfollowPage(Guid pageNodeId, CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await _subscriptions.UnfollowPageAsync(userSub, pageNodeId, cancellationToken);

        TempData["NotificationBanner"] = "You will no longer get emails about this page.";
        return await RedirectToPageAsync(pageNodeId, cancellationToken);
    }

    /// <summary>
    /// Where the subscribe widget sends a signed-out visitor. A form POST cannot survive the
    /// OpenID Connect round trip, so the intent is carried in a GET the authentication middleware
    /// can bounce, and acted on once they come back.
    /// </summary>
    [HttpGet("sign-in")]
    [AllowAnonymous]
    public async Task<IActionResult> SignInToFollow(Guid page, CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null)
        {
            // Not signed in yet: bounce through the identity provider and come straight back here,
            // at which point the branch below runs.
            return Challenge(new Microsoft.AspNetCore.Authentication.AuthenticationProperties
            {
                RedirectUri = Url.Action(nameof(SignInToFollow), "Notifications", new { page })
            });
        }

        // Deliberately a GET that mutates, which is normally wrong. The alternative is showing an
        // interstitial with a "yes, subscribe me" button after the person has already clicked
        // exactly that, and the action is trivially reversible from the same control. Scoped to the
        // caller's own subject, so the worst a forged link achieves is subscribing its own clicker
        // to a page, which they can undo in one click.
        await _subscriptions.FollowPageAsync(await IdentityAsync(userSub), page, cancellationToken);

        TempData["NotificationBanner"] = "You will get an email when this page changes.";
        return await RedirectToPageAsync(page, cancellationToken);
    }

    // ── Mailing lists ───────────────────────────────────────────────────────

    [HttpPost("list/join")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> JoinList(string listKey, string? returnPath, CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await _subscriptions.JoinListAsync(await IdentityAsync(userSub), listKey, cancellationToken);

        TempData["NotificationBanner"] = "You have been added to the mailing list.";
        return RedirectToLocal(returnPath);
    }

    [HttpPost("list/leave")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LeaveList(string listKey, string? returnPath, CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await _subscriptions.LeaveListAsync(userSub, listKey, cancellationToken);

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
    public async Task<IActionResult> ConfirmStopAll(CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var preferences = await _subscriptions.GetPreferencesAsync(userSub, cancellationToken);
        return View("~/Views/Notifications/StopAll.cshtml", new NotificationPreferencesViewModel
        {
            Preferences = preferences,
            Email = _currentUser.Email
        });
    }

    [HttpPost("stop-all")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StopAll(CancellationToken cancellationToken)
    {
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var removed = await _subscriptions.UnsubscribeFromEverythingAsync(userSub, cancellationToken);

        TempData["NotificationBanner"] = removed == 0
            ? "You were not signed up to anything."
            : "You have been unsubscribed from everything.";
        return RedirectToAction(nameof(Index));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private string? UserSub()
    {
        var sub = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    private Task<SubscriberIdentity> IdentityAsync(string userSub) =>
        Task.FromResult(new SubscriberIdentity
        {
            UserSub = userSub,
            Email = _currentUser.Email,
            DisplayName = string.IsNullOrWhiteSpace(_currentUser.DisplayName) ? null : _currentUser.DisplayName,
            OrganisationName = string.IsNullOrWhiteSpace(_currentUser.OrganisationName) ? null : _currentUser.OrganisationName,
            Ukprn = string.IsNullOrWhiteSpace(_currentUser.Ukprn) ? null : _currentUser.Ukprn
        });

    // Back to the page the control was on. Built from the stored path rather than a Referer header
    // or a supplied URL, so there is no value in the request that could redirect somebody offsite.
    private async Task<IActionResult> RedirectToPageAsync(Guid pageNodeId, CancellationToken cancellationToken)
    {
        var node = await _pageNodes.GetNodeByIdAsync(pageNodeId);
        return node is null
            ? RedirectToAction(nameof(Index))
            : Redirect("/" + node.Path.TrimStart('/'));
    }

    // A caller-supplied return path is only ever honoured when it is a local, rooted path. Anything
    // else — an absolute URL, a protocol-relative one, a path traversal — falls back to the
    // preferences page rather than becoming an open redirect.
    private IActionResult RedirectToLocal(string? returnPath) =>
        !string.IsNullOrWhiteSpace(returnPath)
        && Url.IsLocalUrl(returnPath)
            ? Redirect(returnPath)
            : RedirectToAction(nameof(Index));
}
