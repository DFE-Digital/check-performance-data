using System.Security.Claims;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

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
public sealed class NotificationsController(
    ISubscriptionService subscriptions,
    ISubscriberTokenService tokens,
    IOpenSignupService openSignup,
    ISubscriptionReader reader,
    IPageNodeService pageNodes,
    ICurrentUserService currentUser,
    IOpenSignupSourceCheck sourceCheck,
    ITokenPreferencesService tokenPreferences,
    IPageFollowWelcomeQueue welcome,
    ListJoinIntents joinIntents,
    IDataProtectionProvider dataProtection,
    ILogger<NotificationsController> logger,
    IDigestSendTimeTextProvider sendTime) : Controller
{
    // The purpose string is a constant, so the protector is created once per controller instance.
    private readonly IDataProtector _manageTokenProtector = dataProtection.CreateProtector(ManageTokenPurpose);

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
    // enumeration-safe answers as the open mailing-list sign-up below.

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
            return CheckYourEmailForPage(source);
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
        // already following the page.
        return CheckYourEmailForPage(source);
    }

    private ViewResult CheckYourEmailForPage(OpenPageFollowSource source) =>
        View("~/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel
        {
            ListKey = string.Empty,
            ListName = source.Title,
            ForPage = true
        });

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

    // ── Mailing lists ───────────────────────────────────────────────────────

    /// <summary>
    /// The signed-in join: posted by the "join this list" page, which the Email sign-up widget links to.
    /// <paramref name="from"/> is the page that offers the list, and is checked again here, because
    /// a form can be posted without the page.
    /// </summary>
    [HttpPost("list/join")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> JoinList(
        string listKey, string? returnPath, CancellationToken cancellationToken, Guid? from = null)
    {
        // The names-needed re-render belongs to the signed-in person.
        Response.NoStore();
        var userSub = UserSub();
        if (userSub is null) return Challenge();

        if (!await sourceCheck.OffersListAsync(from, listKey, cancellationToken)) return NotOfferedView(listKey);

        // The join page posts no return path, only the page that offers the list. Back to that page.
        // A return path in the request is honoured only when it is local (see RedirectToLocal).
        if (string.IsNullOrWhiteSpace(returnPath)) returnPath = await SourcePagePathAsync(from, cancellationToken);

        return await JoinSignedInAsync(userSub, listKey, from, returnPath, cancellationToken);
    }

    // Joins the signed-in person. A list that requires names, with names on the sign-in that do not
    // pass the rules, gets the names form instead, with no banner.
    private async Task<IActionResult> JoinSignedInAsync(
        string userSub, string listKey, Guid? from, string? returnPath, CancellationToken cancellationToken)
    {
        var joined = await subscriptions.JoinListAsync(
            await IdentityAsync(userSub), listKey, cancellationToken: cancellationToken, sourcePageNodeId: from);

        if (joined == JoinListResult.NamesNeeded)
        {
            var list = await reader.GetListByKeyAsync(listKey, cancellationToken);
            return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
            {
                ListKey = listKey, ListName = list?.Name, NameCollection = list?.NameCollection ?? NameCollection.Required,
                IsSignedIn = true, From = from
            });
        }

        if (joined == JoinListResult.NotJoined) return await NotJoinedViewAsync(listKey, cancellationToken);

        TempData["NotificationBanner"] = "You have been added to the mailing list.";
        return RedirectToLocal(returnPath);
    }

    // Nothing was stored, so no banner and no redirect. A closed list says so. An unknown list, or a
    // sign-in with no email address, gets the not-available page.
    private async Task<ViewResult> NotJoinedViewAsync(string listKey, CancellationToken cancellationToken)
    {
        var list = await reader.GetListByKeyAsync(listKey, cancellationToken);
        return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = listKey, IsClosed = list is { IsActive: false }, NotOffered = list is { IsActive: true }
        });
    }

    // A signed-in visitor asked to join a list that no published page offers.
    private ViewResult NotOfferedView(string listKey) =>
        View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel { ListKey = listKey, NotOffered = true });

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


    // ── One-click unsubscribe (RFC 8058) ────────────────────────────────────
    //
    // These two are the only endpoints in the service reachable with no authentication, no cookie
    // and no antiforgery token, and that is required rather than an oversight. The URL goes in the
    // List-Unsubscribe header, and RFC 8058 says a mail provider acting on it must not be expected
    // to hold a session, follow a redirect chain, or render a confirmation. Anything we demanded
    // beyond the token would simply make the button fail silently in Gmail and Outlook.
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
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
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
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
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
    // For a subscriber with no DfE Sign-in account, who cannot open the signed-in page above. The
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

    // ── Open mailing-list signup ────────────────────────────────────────────
    //
    // With the page follow form above, the only unauthenticated endpoints in the service that cause
    // outbound mail, which is what the double opt-in and the two rate limits are for. Nothing joins a
    // list until the emailed link is clicked, so an address typed by somebody else never starts
    // receiving list mail.

    [HttpGet("lists/{listKey}/join")]
    [AllowAnonymous]
    [RequiresNoStore]
    public async Task<IActionResult> JoinListPage(
        string listKey, CancellationToken cancellationToken, Guid? from = null, string? intent = null, bool signIn = false)
    {
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
        Response.NoStore();

        var list = await reader.GetListByKeyAsync(listKey, cancellationToken);

        // A signed-in visitor never needs the address form: their address is already known and
        // already proven. A GET never joins on its own, because a link from another site can open
        // this page in a signed-in browser. The page asks first, and the join is an antiforgery
        // POST. The one exception is the return from a sign-in that this page started: its link
        // carried a one-time value from this browser's session (ListJoinIntents).
        // A closed or missing list falls through to the page an anonymous visitor sees below.
        if (UserSub() is { } userSub && list is { IsActive: true })
        {
            // Used up first, so a value never works twice, even when a check below refuses.
            var asked = joinIntents.TryConsume(HttpContext.Session, list.Key, intent);

            if (!await sourceCheck.OffersListAsync(from, list.Key, cancellationToken)) return NotOfferedView(listKey);

            if (await reader.IsOnListAsync(userSub, list.Id, cancellationToken)) return RedirectToAction(nameof(Index));

            if (asked)
                return await JoinSignedInAsync(
                    userSub, list.Key, from, await SourcePagePathAsync(from, cancellationToken), cancellationToken);

            return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
            {
                ListKey = list.Key, ListName = list.Name, NameCollection = list.NameCollection,
                ConfirmJoin = true, From = from, Email = currentUser.Email
            });
        }

        // A list nobody created gets the generic "not available" page; a closed one gets a page
        // that says so — either way, ListName stays null so the view never renders the form for a
        // list that would refuse the submission anyway. A list the page does not offer gets the
        // "not available" page too, so a guessed key never shows a list's name. Nothing is written
        // to the session here: the one-time value is issued by the POST of the "sign in to join"
        // button.
        var offer = await AnonymousListOfferAsync(list, from, cancellationToken);
        if (offer == ListOffer.NotOffered) return NotOfferedView(listKey);

        return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
        {
            ListKey = listKey,
            ListName = ActiveListName(list),
            IsClosed = list is { IsActive: false },
            NameCollection = list?.NameCollection ?? NameCollection.None,
            From = from,
            SignInOnly = list is { IsActive: true } && (offer == ListOffer.SignInOnly || signIn)
        });
    }

    /// <summary>
    /// The click on "Sign in to join this list". A POST, so a link on another site cannot start it.
    /// The join page itself is anonymous and never asks the identity provider, so this action does.
    /// It puts a one-time value in this browser's session and returns to the join page with the
    /// source page and the value. The join page joins only when the value matches.
    /// </summary>
    [HttpPost("lists/{listKey}/sign-in")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> StartSignInToJoinList(string listKey, Guid? from, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var list = await reader.GetListByKeyAsync(listKey, cancellationToken);
        // A closed or missing list, or one the page does not offer, gets the page that says so, and
        // nothing is stored. Any audience may sign in to join, so the sign-in setting does not matter.
        if (list is not { IsActive: true } || !await sourceCheck.OffersListAsync(from, list.Key, cancellationToken))
            return new SeeOtherRedirectResult(JoinPageUrl(listKey, from, null));

        var joinPage = JoinPageUrl(list.Key, from, joinIntents.Issue(HttpContext.Session, list.Key));
        if (UserSub() is not null) return new SeeOtherRedirectResult(joinPage);

        return Challenge(new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = joinPage });
    }

    /// <summary>
    /// The old "sign in to join" link. It issues nothing and does not start a sign-in: it shows the
    /// join page, which has the button.
    /// </summary>
    [HttpGet("lists/{listKey}/sign-in")]
    [AllowAnonymous]
    [RequiresNoStore]
    public IActionResult SignInToJoinList(string listKey, Guid? from = null)
    {
        Response.NoStore();
        return LocalRedirect(JoinPageUrl(listKey, from, null));
    }

    private static string JoinPageUrl(string listKey, Guid? from, string? intent)
    {
        var query = new List<string>();
        if (from is { } page) query.Add($"from={page}");
        if (!string.IsNullOrEmpty(intent)) query.Add($"intent={Uri.EscapeDataString(intent)}");

        return $"/notifications/lists/{Uri.EscapeDataString(listKey)}/join"
               + (query.Count > 0 ? "?" + string.Join('&', query) : string.Empty);
    }

    [HttpPost("lists/{listKey}/join")]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> RequestJoinList(
        string listKey, string? email, string? firstName = null, string? lastName = null,
        CancellationToken cancellationToken = default, Guid? from = null, string? website = null)
    {
        // The invalid-name and invalid-address re-render shows the typed address back.
        Response.NoStore();

        // A signed-in visitor joins with the address DfE Sign-in gives them, never one typed here,
        // so the typed address is ignored and they go to the signed-in join page. That page checks
        // that the source page offers the list. Nothing is sent and nothing is stored.
        if (UserSub() is not null) return new SeeOtherRedirectResult(JoinPageUrl(listKey, from, null));

        var list = await reader.GetListByKeyAsync(listKey, cancellationToken);

        // Checked again on the POST: the form can be posted without the GET. The answer depends
        // only on the source page, never on the address, so it tells nobody who is on a list.
        var offer = await AnonymousListOfferAsync(list, from, cancellationToken);
        if (offer == ListOffer.NotOffered) return NotOfferedView(listKey);
        if (offer == ListOffer.SignInOnly)
        {
            return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
            {
                ListKey = listKey,
                ListName = ActiveListName(list),
                NameCollection = list!.NameCollection,
                From = from,
                SignInOnly = true
            });
        }

        // The spam trap: a field people cannot see. A bot fills it in and gets the same page a real
        // request gets, with nothing created or sent. Only for a list that is open: for a closed or
        // missing list the normal path answers, so the two cases look the same.
        if (!string.IsNullOrEmpty(website) && list is { IsActive: true })
        {
            logger.LogInformation("Spam trap filled on the join-a-list form; request ignored");
            return CheckYourEmailForList(listKey, list, email);
        }

        var names = new SubscriberNames(firstName, lastName);

        // The service checks the source page again, so a caller that skips this controller still
        // cannot send a confirmation for a list no page opens to the address form.
        var outcome = await openSignup.RequestAsync(
            email ?? string.Empty, listKey, ClientKey(), names, cancellationToken, from);

        if (outcome is OpenSignupOutcome.InvalidAddress or OpenSignupOutcome.NoSuchList
            or OpenSignupOutcome.RateLimited or OpenSignupOutcome.InvalidName)
        {
            var nameErrors = outcome == OpenSignupOutcome.InvalidName && list is not null
                ? SubscriberNameRules.Validate(list.NameCollection, firstName, lastName).Errors
                : [];

            return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
            {
                ListKey = listKey,
                ListName = ActiveListName(list),
                IsClosed = list is { IsActive: false },
                Email = email,
                FirstName = firstName,
                LastName = lastName,
                NameCollection = list?.NameCollection ?? NameCollection.None,
                Outcome = outcome,
                NameErrors = nameErrors,
                From = from
            });
        }

        // One page for every accepted request, whether the address was new, already pending, or
        // already confirmed on the list. Anything else turns this form into a way of testing
        // whether a given person is on a government mailing list.
        return CheckYourEmailForList(listKey, list, email);
    }

    private ViewResult CheckYourEmailForList(string listKey, MailingListDto? list, string? email) =>
        View("~/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel
        {
            ListKey = listKey,
            ListName = list?.Name,
            Email = email
        });

    /// <summary>
    /// Where the names-only form above posts. Signed-in only — a stranger has no session to carry
    /// this far — and there is no address field, because the address is the one already proved by
    /// DfE Sign-in, never one typed on this page.
    /// </summary>
    [HttpPost("lists/{listKey}/join-names")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> JoinListWithNames(
        string listKey, string? firstName, string? lastName, CancellationToken cancellationToken, Guid? from = null)
    {
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
        Response.NoStore();

        var userSub = UserSub();
        if (userSub is null) return Challenge();

        var list = await reader.GetListByKeyAsync(listKey, cancellationToken);
        if (list is null) return SeeOtherToPreferences();
        if (!list.IsActive) return await NotJoinedViewAsync(listKey, cancellationToken);

        if (!await sourceCheck.OffersListAsync(from, list.Key, cancellationToken)) return NotOfferedView(listKey);

        var validation = SubscriberNameRules.Validate(list.NameCollection, firstName, lastName);
        if (!validation.IsValid)
        {
            return View("~/Views/Notifications/JoinList.cshtml", new JoinListViewModel
            {
                ListKey = listKey, ListName = list.Name, NameCollection = list.NameCollection,
                IsSignedIn = true, FirstName = firstName, LastName = lastName,
                Outcome = OpenSignupOutcome.InvalidName, NameErrors = validation.Errors, From = from
            });
        }

        var joined = await subscriptions.JoinListAsync(
            await IdentityAsync(userSub), listKey, validation.Names, cancellationToken, sourcePageNodeId: from);
        if (joined == JoinListResult.NotJoined) return await NotJoinedViewAsync(listKey, cancellationToken);

        TempData["NotificationBanner"] = "You have been added to the mailing list.";
        return RedirectToLocal(await SourcePagePathAsync(from, cancellationToken));
    }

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

    [HttpGet("preview-link")]
    [AllowAnonymous]
    [RequiresNoStore]
    public IActionResult PreviewLink()
    {
        // The page carries a subscriber's email address or token, so it must not stay in a shared cache.
        Response.NoStore();

        // Where the manage and unsubscribe links of a preview or test email lead. It has no token
        // and does nothing, so a preview cannot unsubscribe anyone.
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        return View("~/Views/Notifications/PreviewLink.cshtml");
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

    // ── Helpers ─────────────────────────────────────────────────────────────

    private const string ConfirmedManageTokenKey = "ConfirmedManageToken";
    private const string ManageTokenPurpose = "Notifications.ConfirmedManageToken";
    private const string CadenceSavedBanner = "Your email preference has been saved.";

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

    // GetListByKeyAsync does not filter on IsActive, so the name of a closed list still comes back —
    // this is the one place that decides whether a visitor-facing page is allowed to show it.
    private static string? ActiveListName(MailingListDto? list) => list is { IsActive: true } ? list.Name : null;

    private enum ListOffer { Open, SignInOnly, NotOffered }

    // What the page a visitor who is not signed in came from offers them for an active list: the
    // address form, a sign-in, or nothing (IOpenSignupSourceCheck decides). A missing or closed list
    // counts as open here, so it keeps its own page.
    private async Task<ListOffer> AnonymousListOfferAsync(
        MailingListDto? list, Guid? from, CancellationToken cancellationToken)
    {
        if (list is not { IsActive: true }) return ListOffer.Open;
        if (await sourceCheck.AllowsOpenListSignupAsync(from, list.Key, cancellationToken)) return ListOffer.Open;
        return await sourceCheck.OffersListAsync(from, list.Key, cancellationToken)
            ? ListOffer.SignInOnly
            : ListOffer.NotOffered;
    }

    // Identifies the caller for rate-limiting purposes only. See ClientNetworkKey. The per-client limit
    // is only as good as the address it reads: CoreWebExtensions trusts X-Forwarded-For from any peer, so
    // the limit relies on the ingress being the only path in to the service.
    private string ClientKey() => ClientNetworkKey.For(HttpContext?.Connection?.RemoteIpAddress);

    private string? UserSub()
    {
        var sub = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    private string? ClaimValue(string primary, string fallback)
    {
        var value = User?.FindFirst(primary)?.Value ?? User?.FindFirst(fallback)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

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
        var created = await subscriptions.FollowPageAsync(await IdentityAsync(userSub), pageNodeId, cancellationToken);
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

    private Task<SubscriberIdentity> IdentityAsync(string userSub) =>
        Task.FromResult(new SubscriberIdentity
        {
            UserSub = userSub,
            Email = currentUser.Email,
            DisplayName = string.IsNullOrWhiteSpace(currentUser.DisplayName) ? null : currentUser.DisplayName,
            FirstName = ClaimValue(ClaimTypes.GivenName, "given_name"),
            LastName = ClaimValue(ClaimTypes.Surname, "family_name"),
            OrganisationName = string.IsNullOrWhiteSpace(currentUser.OrganisationName) ? null : currentUser.OrganisationName,
            Ukprn = string.IsNullOrWhiteSpace(currentUser.Ukprn) ? null : currentUser.Ukprn,
            OrganisationUrn = string.IsNullOrWhiteSpace(currentUser.OrganisationUrn) ? null : currentUser.OrganisationUrn,
            OrganisationLaestab = string.IsNullOrWhiteSpace(currentUser.OrganisationLaestab) ? null : currentUser.OrganisationLaestab,
            OrganisationTypeId = string.IsNullOrWhiteSpace(currentUser.OrganisationTypeId) ? null : currentUser.OrganisationTypeId
        });

    // Back to the page the control was on. Built from the stored path rather than a Referer header
    // or a supplied URL, so there is no value in the request that could redirect somebody offsite.
    // Only a published page: the path of a draft is not for the public.
    private async Task<IActionResult> RedirectToPageAsync(Guid pageNodeId, CancellationToken cancellationToken)
    {
        if (!await sourceCheck.IsPublishedPageAsync(pageNodeId, cancellationToken)) return SeeOtherToPreferences();

        var node = await pageNodes.GetNodeByIdAsync(pageNodeId);
        return node is null
            ? SeeOtherToPreferences()
            : new SeeOtherRedirectResult("/" + node.Path.TrimStart('/'));
    }

    // The stored path of the published page that offers the list, or null when there is none. The
    // page id never becomes a URL by itself, and the path of a draft is not for the public.
    private async Task<string?> SourcePagePathAsync(Guid? from, CancellationToken cancellationToken)
    {
        if (from is not { } pageId || !await sourceCheck.IsPublishedPageAsync(pageId, cancellationToken)) return null;
        var node = await pageNodes.GetNodeByIdAsync(pageId);
        return node is null ? null : "/" + node.Path.TrimStart('/');
    }

    // A caller-supplied return path is only honoured when it is a local, rooted path. The rule is
    // Url.IsLocalUrl: it accepts a path on this site and refuses an absolute URL, a protocol-relative
    // one and a path traversal. Anything refused falls back to the preferences page, so the value
    // cannot become an open redirect.
    private IActionResult RedirectToLocal(string? returnPath) =>
        !string.IsNullOrWhiteSpace(returnPath)
        && Url.IsLocalUrl(returnPath)
        && LocalUrl.SafeOrNull(returnPath) is { } local
            ? new SeeOtherRedirectResult(local)
            : SeeOtherToPreferences();

    // Every POST redirects with 303, so the browser fetches the target with GET.
    private static SeeOtherRedirectResult SeeOtherToPreferences() => new("/notifications");

    private static SeeOtherRedirectResult SeeOtherToTokenPreferences(string token) =>
        new("/notifications/preferences/" + Uri.EscapeDataString(token));
}
