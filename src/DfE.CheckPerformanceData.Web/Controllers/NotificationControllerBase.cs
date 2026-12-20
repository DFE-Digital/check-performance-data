using System.Security.Claims;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Common;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

/// <summary>
/// The helpers that the visitor-facing notification controllers share. The controllers are
/// <see cref="NotificationPreferencesController"/>, <see cref="NotificationPageFollowController"/>,
/// <see cref="NotificationListSignupController"/>, <see cref="NotificationSignupConfirmationController"/>
/// and <see cref="NotificationLinksController"/>. All of them are under <c>/notifications</c>.
/// </summary>
/// <remarks>
/// Two rules shape these controllers:
/// <list type="bullet">
/// <item>A signed-in caller's subscriptions are always resolved from their OWN subject claim. No
/// signed-in action takes a subscriber id, a user id or an email address from the request, so there
/// is no parameter an attacker could change to read or alter somebody else's subscriptions. The two
/// anonymous sign-up forms do take a typed address, but only to send it a confirmation link: nothing
/// changes until that address's owner follows the link.</item>
/// <item>Every accepted mutation redirects (303) rather than rendering. These are POST endpoints
/// reached from a content page, and a rendered response would leave the browser able to replay the
/// POST on refresh. A refused request (a validation error, a limit, a list that is not offered)
/// renders the form again with its message, which sends nothing.</item>
/// </list>
/// </remarks>
public abstract class NotificationControllerBase : Controller
{
    protected const string CadenceSavedBanner = "Your email preference has been saved.";

    protected string? UserSub()
    {
        var sub = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    // Identifies the caller for rate-limiting purposes only. See ClientNetworkKey. The per-client limit
    // is only as good as the address it reads: CoreWebExtensions trusts X-Forwarded-For from any peer, so
    // the limit relies on the ingress being the only path in to the service.
    protected string ClientKey() => ClientNetworkKey.For(HttpContext?.Connection?.RemoteIpAddress);

    // The signed-in person as a subscriber. The address and the organisation come from the sign-in,
    // never from the request.
    protected SubscriberIdentity SignedInIdentity(ICurrentUserService currentUser, string userSub) =>
        new()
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
        };

    // The stored path of a published page, or null when there is none. The page id never becomes a
    // URL by itself, and the path of a draft is not for the public.
    protected static async Task<string?> PublishedPagePathAsync(
        IOpenSignupSourceCheck sourceCheck, IPageNodeService pageNodes, Guid? page, CancellationToken cancellationToken)
    {
        if (page is not { } pageId || !await sourceCheck.IsPublishedPageAsync(pageId, cancellationToken)) return null;
        var node = await pageNodes.GetNodeByIdAsync(pageId);
        return node is null ? null : "/" + node.Path.TrimStart('/');
    }

    // A caller-supplied return path is only honoured when it is a local, rooted path. The rule is
    // Url.IsLocalUrl: it accepts a path on this site and refuses an absolute URL, a protocol-relative
    // one and a path traversal. Anything refused falls back to the preferences page, so the value
    // cannot become an open redirect.
    protected IActionResult RedirectToLocal(string? returnPath) =>
        !string.IsNullOrWhiteSpace(returnPath)
        && Url.IsLocalUrl(returnPath)
        && LocalUrl.SafeOrNull(returnPath) is { } local
            ? new SeeOtherRedirectResult(local)
            : SeeOtherToPreferences();

    // Every POST redirects with 303, so the browser fetches the target with GET.
    protected static SeeOtherRedirectResult SeeOtherToPreferences() => new("/notifications");

    private string? ClaimValue(string primary, string fallback)
    {
        var value = User?.FindFirst(primary)?.Value ?? User?.FindFirst(fallback)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
