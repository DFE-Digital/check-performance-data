using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Following a page: the signed-in follow and unfollow buttons, the sign-in that starts from the
// follow button, and the address form for a visitor who is not signed in.
[Route("/notifications")]
public sealed class NotificationPageFollowController(
    ISubscriptionService subscriptions,
    IOpenSignupService openSignup,
    IPageNodeService pageNodes,
    ICurrentUserService currentUser,
    IOpenSignupSourceCheck sourceCheck,
    IPageFollowWelcomeQueue welcome,
    ListJoinIntents joinIntents,
    ILogger<NotificationPageFollowController> logger) : NotificationControllerBase
{
    // ── Page watching ───────────────────────────────────────────────────────

    [HttpPost("page/follow")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> FollowPage(Guid pageNodeId, CancellationToken cancellationToken)
    {
        Response.NoStore();

        // A page that does not offer a follow (unknown, unpublished, or with no page-mode Email
        // sign-up widget) is a 404, before anything is stored.
        if (!await sourceCheck.OffersPageFollowAsync(pageNodeId, cancellationToken)) return NotFound();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        TempData["NotificationBanner"] = await FollowAndWelcomeAsync(userSub, pageNodeId, cancellationToken);
        return await RedirectToPageAsync(pageNodeId, cancellationToken);
    }

    [HttpPost("page/unfollow")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> UnfollowPage(Guid pageNodeId, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        await subscriptions.UnfollowPageAsync(userSub, pageNodeId, cancellationToken);

        TempData["NotificationBanner"] = "You will no longer get emails about this page.";
        return await RedirectToPageAsync(pageNodeId, cancellationToken);
    }

    /// <summary>
    /// The click on "sign in to get emails about this page". A POST, so a link on another site
    /// cannot start it. It puts a one-time value in this browser's session, then goes to the
    /// sign-in with a return URL that carries the value (see <see cref="ListJoinIntents"/>).
    /// </summary>
    [HttpPost("sign-in")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> StartSignInToFollow(Guid page, CancellationToken cancellationToken)
    {
        Response.NoStore();

        // Checked before anything is stored or any sign-in starts, so a page that offers no follow
        // never reaches the identity provider.
        if (!await sourceCheck.OffersPageFollowAsync(page, cancellationToken)) return NotFound();

        var intent = joinIntents.Issue(HttpContext.Session, ListJoinIntents.PageSubject(page));
        var returnUrl = $"/notifications/sign-in?page={page}&intent={Uri.EscapeDataString(intent)}";
        if (UserSub() is not null) return new SeeOtherRedirectResult(returnUrl);

        return Challenge(new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = returnUrl });
    }

    /// <summary>
    /// Where a visitor lands after the sign-in that <see cref="StartSignInToFollow"/> started. It
    /// follows the page only when the one-time value in the URL matches the one in this browser's
    /// session. Any other GET, such as a link from another site, shows a page that asks first.
    /// </summary>
    [HttpGet("sign-in")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> SignInToFollow(Guid page, CancellationToken cancellationToken, string? intent = null)
    {
        Response.NoStore();

        // Checked before the sign-in bounce, so a link to a page that offers no follow never reaches
        // the identity provider.
        if (!await sourceCheck.OffersPageFollowAsync(page, cancellationToken)) return NotFound();

        var userSub = UserSub();
        if (userSub is null)
        {
            // Not signed in yet: bounce through the identity provider and come straight back here.
            // This writes nothing, so a crawler that follows the link makes no session.
            var back = $"/notifications/sign-in?page={page}"
                       + (string.IsNullOrEmpty(intent) ? string.Empty : "&intent=" + Uri.EscapeDataString(intent));
            return Challenge(new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = back });
        }

        // Used up first, so a value never works twice, even when it is wrong.
        if (!joinIntents.TryConsume(HttpContext.Session, ListJoinIntents.PageSubject(page), intent))
        {
            return View("~/Views/Notifications/ConfirmFollowPage.cshtml", new FollowPageViewModel { PageId = page });
        }

        TempData["NotificationBanner"] = await FollowAndWelcomeAsync(userSub, page, cancellationToken);
        return await RedirectToPageAsync(page, cancellationToken);
    }

    // ── Following a page without signing in ─────────────────────────────────
    //
    // Offered only from a published page whose page-mode Email sign-up widget has "Only people
    // signed in with DfE Sign-in can sign up" unticked. Uses the same double opt-in, rate limits and
    // enumeration-safe answers as the open mailing-list sign-up (NotificationListSignupController).

    [HttpGet("pages/{page:guid}/follow")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> FollowPageForm(Guid page, CancellationToken cancellationToken, bool name = false)
    {
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
        Response.NoStore();

        // A signed-in visitor never needs the address form: the sign-in route follows the page.
        if (UserSub() is not null) return RedirectToAction(nameof(SignInToFollow), new { page });

        var source = await sourceCheck.GetOpenPageFollowAsync(page, cancellationToken);
        return FollowPageView(page, WithNames(source, name));
    }

    // Name fields show only when the visitor came from a widget that asks for them ("name" on the
    // link) AND the published page has such a widget. Two widgets on one page can then differ.
    private static OpenPageFollowSource? WithNames(OpenPageFollowSource? source, bool name) =>
        source is null ? null : source with { AskName = source.AskName && name };

    [HttpPost("pages/{page:guid}/follow")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> RequestFollowPage(
        Guid page, string? email, string? firstName, string? lastName, CancellationToken cancellationToken,
        bool name = false, string? website = null)
    {
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
        Response.NoStore();

        if (UserSub() is not null) return new SeeOtherRedirectResult("/notifications/sign-in?page=" + page);

        // Checked again on the POST: the form can be posted without the GET. The answer depends
        // only on the page, never on the address, so it tells nobody who follows the page.
        var source = WithNames(await sourceCheck.GetOpenPageFollowAsync(page, cancellationToken), name);
        if (source is null) return FollowPageView(page, null);

        // The spam trap: a field people cannot see. A bot fills it in and gets the same page a real
        // request gets, with nothing created or sent.
        if (!string.IsNullOrEmpty(website))
        {
            logger.LogInformation("Spam trap filled on the follow-a-page form; request ignored");
            return RedirectToCheckYourEmail(page);
        }

        var outcome = await openSignup.RequestPageFollowAsync(
            email ?? string.Empty, source, ClientKey(), new SubscriberNames(firstName, lastName), cancellationToken);

        if (outcome != OpenSignupOutcome.Accepted)
        {
            return FollowPageView(page, source, new FollowPageViewModel
            {
                PageId = page,
                Email = email,
                FirstName = firstName,
                LastName = lastName,
                Outcome = outcome,
                NameErrors = outcome == OpenSignupOutcome.InvalidName
                    ? SubscriberNameRules.Validate(NameCollection.Optional, firstName, lastName).Errors
                    : []
            });
        }

        // One page for every accepted request, whether the address was new, already pending, or
        // already following the page. It is a redirect, so a refresh asks for the page again
        // instead of posting the form again.
        return RedirectToCheckYourEmail(page);
    }

    private static SeeOtherRedirectResult RedirectToCheckYourEmail(Guid page) =>
        new($"/notifications/pages/{page}/follow/check-your-email");

    /// <summary>
    /// Where every accepted follow request lands. It sends nothing. It names the page only while the
    /// page still offers the form; the name depends on the page alone, never on an address.
    /// </summary>
    [HttpGet("pages/{page:guid}/follow/check-your-email")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> CheckYourEmailForPage(Guid page, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var source = await sourceCheck.GetOpenPageFollowAsync(page, cancellationToken);
        return View("~/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty,
            ListName = source?.Title,
            ForPage = true
        });
    }

    // The form, or the sign-in-only page when the page does not allow the form. The values a
    // refused request typed come back in it.
    private ViewResult FollowPageView(Guid page, OpenPageFollowSource? source, FollowPageViewModel? typed = null) =>
        View("~/Views/Notifications/FollowPage.cshtml", new FollowPageViewModel
        {
            PageId = page,
            PageTitle = source?.Title,
            AskName = source?.AskName ?? false,
            SignInOnly = source is null,
            Email = typed?.Email,
            FirstName = typed?.FirstName,
            LastName = typed?.LastName,
            Outcome = typed?.Outcome,
            NameErrors = typed?.NameErrors ?? []
        });

    // The welcome email goes only with a follow this call created, so a second click, a replayed
    // POST or a sign-in bounce for a page already followed sends nothing.
    internal const string FollowingBanner = "You will get an email when this page changes.";
    internal const string NoEmailToFollowBanner =
        "We could not follow this page because your account has no email address.";

    // Returns the banner to show. FollowPageAsync returns false for "already following" and for a
    // double click that lost the race, where the follow exists and the usual banner is right. It
    // also returns false for an account with no email claim, where nothing was stored, and saying
    // "you will get an email" would be untrue.
    private async Task<string> FollowAndWelcomeAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken)
    {
        var created = await subscriptions.FollowPageAsync(SignedInIdentity(currentUser, userSub), pageNodeId, cancellationToken);
        if (created)
        {
            // Queued, not sent here: a slow GOV.UK Notify call must not delay the redirect. The
            // welcome is optional, so a full queue drops it. The banner promises only the page-change
            // email, never the welcome.
            if (!welcome.TryEnqueue(new PageFollowWelcome(userSub, pageNodeId)))
            {
                logger.LogWarning(
                    "The welcome queue is full; no page-follow welcome was queued for page {PageNodeId}.",
                    pageNodeId);
            }

            return FollowingBanner;
        }

        return string.IsNullOrWhiteSpace(currentUser.Email) ? NoEmailToFollowBanner : FollowingBanner;
    }

    // Back to the page the control was on. Built from the stored path rather than a Referer header
    // or a supplied URL, so there is no value in the request that could redirect somebody offsite.
    // Only a published page: the path of a draft is not for the public.
    private async Task<IActionResult> RedirectToPageAsync(Guid pageNodeId, CancellationToken cancellationToken) =>
        await PublishedPagePathAsync(sourceCheck, pageNodes, pageNodeId, cancellationToken) is { } path
            ? new SeeOtherRedirectResult(path)
            : SeeOtherToPreferences();
}
