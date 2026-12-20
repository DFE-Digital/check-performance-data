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

// Joining a mailing list: the "join this list" page, the signed-in join, the sign-in that starts
// from that page, and the address form for a visitor who is not signed in.
[Route("/notifications")]
public sealed class NotificationListSignupController(
    ISubscriptionService subscriptions,
    IOpenSignupService openSignup,
    ISubscriptionReader reader,
    IPageNodeService pageNodes,
    ICurrentUserService currentUser,
    IOpenSignupSourceCheck sourceCheck,
    ListJoinIntents joinIntents,
    ILogger<NotificationListSignupController> logger) : NotificationControllerBase
{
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
            SignedInIdentity(currentUser, userSub), listKey, cancellationToken: cancellationToken, sourcePageNodeId: from);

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

    // ── Open mailing-list signup ────────────────────────────────────────────
    //
    // With the follow-a-page form (NotificationPageFollowController), the only unauthenticated endpoints in the service that cause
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

            if (await reader.IsOnListAsync(userSub, list.Id, cancellationToken)) return RedirectToAction(
                nameof(NotificationPreferencesController.Index), NotificationPreferencesController.Name);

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
            return RedirectToCheckYourEmail(listKey);
        }

        var names = new SubscriberNames(firstName, lastName);

        // The service checks the source page again, so a caller that skips this controller still
        // cannot send a confirmation for a list no page opens to the address form.
        var outcome = await openSignup.RequestAsync(
            email ?? string.Empty, listKey, ClientKey(), names, cancellationToken, from);

        // The rate-limited answer is not the same as the normal one: it shows the form again with a
        // message, and the normal one redirects. We accept that. The limit depends on the client and
        // the address, not on whether the address is on a list, so the difference does not tell a
        // caller whether a given person is subscribed. Making them identical would hide the limit
        // from a real person who needs to know why nothing was sent.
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
        // whether a given person is on a government mailing list. It is a redirect, so a refresh
        // asks for the page again instead of posting the form again.
        return RedirectToCheckYourEmail(listKey);
    }

    private static SeeOtherRedirectResult RedirectToCheckYourEmail(string listKey) =>
        new($"/notifications/lists/{Uri.EscapeDataString(listKey)}/check-your-email");

    /// <summary>
    /// Where every accepted join request lands. It reads nothing and sends nothing, and it says the
    /// same for any list, open or not, so it tells nobody anything the form did not.
    /// </summary>
    [HttpGet("lists/{listKey}/check-your-email")]
    [AllowAnonymous]
    [RequiresNoStore]
    public IActionResult CheckYourEmailForList(string listKey)
    {
        Response.NoStore();
        return View("~/Views/Notifications/CheckYourEmail.cshtml", new JoinListViewModel { ListKey = listKey });
    }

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
            SignedInIdentity(currentUser, userSub), listKey, validation.Names, cancellationToken, sourcePageNodeId: from);
        if (joined == JoinListResult.NotJoined) return await NotJoinedViewAsync(listKey, cancellationToken);

        TempData["NotificationBanner"] = "You have been added to the mailing list.";
        return RedirectToLocal(await SourcePagePathAsync(from, cancellationToken));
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

    // The stored path of the published page that offers the list, or null when there is none. The
    // page id never becomes a URL by itself, and the path of a draft is not for the public.
    private Task<string?> SourcePagePathAsync(Guid? from, CancellationToken cancellationToken) =>
        PublishedPagePathAsync(sourceCheck, pageNodes, from, cancellationToken);
}
