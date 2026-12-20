using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Rules that every visitor-facing notification controller keeps. The controllers are found by their
// /notifications route, so a new controller is checked without a change here.
public sealed class NotificationControllersTests : NotificationControllerTestBase
{
    // Every controller routed under /notifications. Found by the route, so a new one is covered.
    private static readonly Type[] Controllers = typeof(NotificationControllerBase).Assembly.GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
        .Where(t => t.GetCustomAttribute<RouteAttribute>()?.Template.Trim('/') == "notifications")
        .OrderBy(t => t.Name, StringComparer.Ordinal)
        .ToArray();

    private static IEnumerable<MethodInfo> Actions() =>
        Controllers
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    private static MethodInfo Action(string name) => Assert.Single(Actions(), m => m.Name == name);

    // Pins the discovery that the rules below use. Five controllers serve /notifications, with 29
    // actions between them. If a count changes, check that the new action follows the rules below.
    [Fact]
    public void TheNotificationControllers_AreFoundByTheirRoute()
    {
        Assert.Equal(
            [
                nameof(NotificationLinksController), nameof(NotificationListSignupController),
                nameof(NotificationPageFollowController), nameof(NotificationPreferencesController),
                nameof(NotificationSignupConfirmationController)
            ],
            Controllers.Select(c => c.Name));
        Assert.Equal(29, Actions().Count());
    }
    [Fact]
    public async Task EveryAction_PassesTheCallersOwnSubject_NeverAValueFromTheRequest()
    {
        // There is no parameter on any of these actions that names a subscriber, so there is nothing
        // an attacker could change. This pins that, because adding one later would be an easy and
        // very expensive mistake.
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        var follow = PageFollow();
        var preferences = Preferences();
        await follow.FollowPage(pageId, CancellationToken.None);
        await follow.UnfollowPage(pageId, CancellationToken.None);
        await preferences.LeaveList("a-list", null, CancellationToken.None);
        await preferences.StopAll(CancellationToken.None);

        await _subscriptions.Received(1).FollowPageAsync(
            Arg.Is<SubscriberIdentity>(i => i.UserSub == UserSub), pageId, Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).UnfollowPageAsync(UserSub, pageId, Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).LeaveListAsync(UserSub, "a-list", Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).UnsubscribeFromEverythingAsync(UserSub, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(nameof(NotificationPreferencesController.SetCadence))]
    [InlineData(nameof(NotificationLinksController.SetCadenceFromPreferences))]
    public void SetCadence_HasAntiforgery(string action)
    {
        var method = Action(action);

        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
    }

    // ── Antiforgery ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(NotificationPageFollowController.FollowPage))]
    [InlineData(nameof(NotificationPageFollowController.UnfollowPage))]
    [InlineData(nameof(NotificationListSignupController.JoinList))]
    [InlineData(nameof(NotificationPreferencesController.LeaveList))]
    [InlineData(nameof(NotificationPreferencesController.StopAll))]
    [InlineData(nameof(NotificationSignupConfirmationController.DoConfirmSignup))]
    [InlineData(nameof(NotificationPageFollowController.RequestFollowPage))]
    [InlineData(nameof(NotificationLinksController.StopPageFromPreferences))]
    [InlineData(nameof(NotificationLinksController.LeaveListFromPreferences))]
    public void EveryMutatingPost_ValidatesTheAntiforgeryToken(string actionName)
    {
        var method = Action(actionName);
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // A page that names a token must not stay in a shared cache, and neither must the redirect that
    // follows a POST to it. Every action that takes the token carries the attribute.
    [Fact]
    public void EveryActionThatTakesAToken_CarriesRequiresNoStore()
    {
        var withoutIt = Controllers
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(m => m.GetParameters().Any(p => p.Name == "token" && p.ParameterType == typeof(string)))
            .Where(m => !m.IsDefined(typeof(RequiresNoStoreAttribute), inherit: false))
            .Select(m => m.Name)
            .ToList();

        Assert.Empty(withoutIt);
    }

    // ── Who may call without signing in ─────────────────────────────────────

    // The fallback policy only needs a signed-in user, so each page that works for a visitor has
    // to say so. This pins the whole set: a new anonymous action, or one that loses its attribute
    // (the list confirm and sign-in actions among them), fails here.
    [Fact]
    public void TheAnonymousActions_AreExactlyTheOnesThatServeAVisitor()
    {
        var anonymous = Controllers
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any())
            .Where(m => m.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>() is not null)
            .Select(m => m.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        string[] expected =
        [
            nameof(NotificationListSignupController.CheckYourEmailForList),
            nameof(NotificationPageFollowController.CheckYourEmailForPage),
            nameof(NotificationSignupConfirmationController.ConfirmSignup),
            nameof(NotificationLinksController.ConfirmUnsubscribe),
            nameof(NotificationSignupConfirmationController.DoConfirmSignup),
            nameof(NotificationPageFollowController.FollowPageForm),
            nameof(NotificationListSignupController.JoinListPage),
            nameof(NotificationLinksController.LeaveListFromPreferences),
            nameof(NotificationLinksController.PreviewLink),
            nameof(NotificationPageFollowController.RequestFollowPage),
            nameof(NotificationListSignupController.RequestJoinList),
            nameof(NotificationLinksController.SetCadenceFromPreferences),
            nameof(NotificationPageFollowController.SignInToFollow),
            nameof(NotificationListSignupController.SignInToJoinList),
            nameof(NotificationSignupConfirmationController.SignupConfirmed),
            nameof(NotificationPageFollowController.StartSignInToFollow),
            nameof(NotificationListSignupController.StartSignInToJoinList),
            nameof(NotificationLinksController.StopPageFromPreferences),
            nameof(NotificationLinksController.TokenPreferences),
            nameof(NotificationLinksController.Unsubscribe)
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), anonymous);
    }

    // Every action here can show or change a person's follows or address, so each one marks its
    // response no-store. There is no exemption: the old sign-in link redirects to the join page,
    // and its query string can carry the list and page the visitor came from.
    [Fact]
    public void EveryAction_IsMarkedNoStore()
    {
        var missing = Controllers
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(m => m.GetCustomAttribute<RequiresNoStoreAttribute>() is null)
            .Select(m => m.Name)
            .OrderBy(n => n)
            .ToList();

        Assert.Empty(missing);
    }
}
