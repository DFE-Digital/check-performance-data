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

// The controller's two standing rules: every action resolves the subscriber from the caller's OWN
// subject claim and never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationsControllerTests
{
    private const string UserSub = "dsi-caller";

    private readonly ISubscriptionService _subscriptions = Substitute.For<ISubscriptionService>();
    private readonly ISubscriberTokenService _tokens = Substitute.For<ISubscriberTokenService>();
    private readonly IOpenSignupService _openSignup = Substitute.For<IOpenSignupService>();
    private readonly ISubscriptionReader _reader = Substitute.For<ISubscriptionReader>();
    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IOpenSignupSourceCheck _sourceCheck = Substitute.For<IOpenSignupSourceCheck>();
    private readonly ITokenPreferencesService _tokenPreferences = Substitute.For<ITokenPreferencesService>();
    private readonly IPageFollowWelcomeQueue _welcome = Substitute.For<IPageFollowWelcomeQueue>();
    private readonly ListJoinIntents _joinIntents = new(new FakeTimeProvider(DateTimeOffset.UtcNow));
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtectionProvider _protection =
        new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
    private readonly ISession _session = new DfE.CheckPerformanceData.Application.UnitTests.Web.Session.ListJoinIntentsTests.FakeSession();
    private readonly CapturingLogger _logger = new();
    private readonly IDigestSendTimeTextProvider _sendTime = Substitute.For<IDigestSendTimeTextProvider>();

    // The page an Email sign-up widget sent the visitor from. The source check is a substitute that
    // refuses by default, so a test that wants the address form has to say so.
    private static readonly Guid SourcePage = new("bbbbbbbb-0000-0000-0000-000000000002");

    private void AllowOpenSignupFromTheSourcePage() =>
        _sourceCheck.AllowsOpenListSignupAsync(SourcePage, "ks4", Arg.Any<CancellationToken>()).Returns(true);

    // The source page has a published Email sign-up widget for the list, so a signed-in visitor may
    // join it from there. The substitute refuses every other page and list.
    private void OfferTheListOnTheSourcePage(string listKey = "ks4") =>
        _sourceCheck.OffersListAsync(SourcePage, listKey, Arg.Any<CancellationToken>()).Returns(true);

    private NotificationsController Sut(bool signedIn = true, string? givenName = null, string? familyName = null)
    {
        _currentUser.Email.Returns("head@school.test");
        _currentUser.DisplayName.Returns("Head");
        _currentUser.OrganisationName.Returns("Test School");
        _currentUser.Ukprn.Returns("10001234");
        _welcome.TryEnqueue(default!).ReturnsForAnyArgs(true);
        _sourceCheck.IsPublishedPageAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _sourceCheck.OffersPageFollowAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        var controller = new NotificationsController(
            _subscriptions, _tokens, _openSignup, _reader, _pageNodes, _currentUser, _sourceCheck, _tokenPreferences,
            _welcome, _joinIntents, _protection, _logger, _sendTime);
        var httpContext = new DefaultHttpContext { Session = _session };
        if (signedIn)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserSub) };
            if (givenName is not null) claims.Add(new Claim(ClaimTypes.GivenName, givenName));
            if (familyName is not null) claims.Add(new Claim(ClaimTypes.Surname, familyName));
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
        }

        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());

        // Url.IsLocalUrl is what stands between returnPath and an open redirect, so the helper has
        // to be the real one rather than a substitute that would wave everything through.
        controller.Url = new UrlHelper(new ActionContext(
            httpContext, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
        return controller;
    }

    // ── Own-subject scoping ─────────────────────────────────────────────────

    [Fact]
    public async Task Index_ReadsSubscriptionsForTheCallersOwnSubject()
    {
        _subscriptions.GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>())
            .Returns(new SubscriptionPreferences { Pages = [], Lists = [], HasAnySubscription = false });

        var result = await Sut().Index(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationPreferencesViewModel>(view.Model);
        Assert.Equal("head@school.test", model.Email);
        await _subscriptions.Received(1).GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_PassesSuppressionToTheView()
    {
        var suppressedAt = DateTime.UtcNow;
        _subscriptions.GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>())
            .Returns(new SubscriptionPreferences
            {
                Pages = [], Lists = [], HasAnySubscription = false, SuppressedAtUtc = suppressedAt
            });

        var result = await Sut().Index(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationPreferencesViewModel>(view.Model);
        Assert.True(model.Preferences.IsSuppressed);
        Assert.Equal(suppressedAt, model.Preferences.SuppressedAtUtc);
    }

    [Fact]
    public async Task EveryAction_PassesTheCallersOwnSubject_NeverAValueFromTheRequest()
    {
        // There is no parameter on any of these actions that names a subscriber, so there is nothing
        // an attacker could change. This pins that, because adding one later would be an easy and
        // very expensive mistake.
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        var sut = Sut();
        await sut.FollowPage(pageId, CancellationToken.None);
        await sut.UnfollowPage(pageId, CancellationToken.None);
        await sut.LeaveList("a-list", null, CancellationToken.None);
        await sut.StopAll(CancellationToken.None);

        await _subscriptions.Received(1).FollowPageAsync(
            Arg.Is<SubscriberIdentity>(i => i.UserSub == UserSub), pageId, Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).UnfollowPageAsync(UserSub, pageId, Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).LeaveListAsync(UserSub, "a-list", Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).UnsubscribeFromEverythingAsync(UserSub, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_WhenNotSignedIn_Challenges()
    {
        var result = await Sut(signedIn: false).Index(CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().GetPreferencesAsync(default!, default);
    }

    [Fact]
    public async Task FollowPage_ForANewFollow_QueuesTheWelcomeEmail_AndDoesNotWaitForIt()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(true);

        await Sut().FollowPage(pageId, CancellationToken.None);

        _welcome.Received(1).TryEnqueue(Arg.Is<PageFollowWelcome>(w => w.UserSub == UserSub && w.PageNodeId == pageId));
    }

    [Fact]
    public async Task FollowPage_WhenTheWelcomeQueueIsFull_StillFollows_AndLogsIdsOnly()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(true);
        var sut = Sut();
        _welcome.TryEnqueue(default!).ReturnsForAnyArgs(false);

        await sut.FollowPage(pageId, CancellationToken.None);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(pageId.ToString(), entry.Message);
        Assert.DoesNotContain("head@school.test", entry.Message);
        Assert.DoesNotContain(UserSub, entry.Message);
    }

    [Fact]
    public async Task FollowPage_WhenAlreadyFollowing_SendsNoWelcomeEmail()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(false);

        await Sut().FollowPage(pageId, CancellationToken.None);

        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    // An account with no email address cannot follow anything: nothing is stored, so the banner
    // must not say that emails will come.
    [Fact]
    public async Task FollowPage_WithNoEmailOnTheAccount_SaysTheFollowCouldNotBeMade()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(false);
        var sut = Sut();
        _currentUser.Email.Returns("");

        await sut.FollowPage(pageId, CancellationToken.None);

        Assert.Equal(
            "We could not follow this page because your account has no email address.",
            sut.TempData["NotificationBanner"]);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task SignInToFollow_WithNoEmailOnTheAccount_SaysTheFollowCouldNotBeMade()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(false);
        var intent = _joinIntents.Issue(_session, ListJoinIntents.PageSubject(pageId));
        var sut = Sut();
        _currentUser.Email.Returns("  ");

        await sut.SignInToFollow(pageId, CancellationToken.None, intent);

        Assert.Equal(
            "We could not follow this page because your account has no email address.",
            sut.TempData["NotificationBanner"]);
    }

    // False also means "already following" or "a double click made it first": the follow exists,
    // so the usual banner is right.
    [Fact]
    public async Task FollowPage_WhenAlreadyFollowing_KeepsTheFollowingBanner()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(false);
        var sut = Sut();

        await sut.FollowPage(pageId, CancellationToken.None);

        Assert.Equal("You will get an email when this page changes.", sut.TempData["NotificationBanner"]);
    }

    [Fact]
    public async Task SignInToFollow_ForANewFollow_QueuesTheWelcomeEmail_AndDoesNotWaitForIt()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(true);

        var intent = _joinIntents.Issue(_session, ListJoinIntents.PageSubject(pageId));

        await Sut().SignInToFollow(pageId, CancellationToken.None, intent);

        _welcome.Received(1).TryEnqueue(Arg.Is<PageFollowWelcome>(w => w.UserSub == UserSub && w.PageNodeId == pageId));
    }

    // A GET alone never follows. A link on another site can open this route in a signed-in
    // browser, and that browser holds no one-time value.
    [Fact]
    public async Task SignInToFollow_SignedIn_WithNoValue_FollowsNothing_SendsNothing_AndAsksFirst()
    {
        var pageId = Guid.NewGuid();

        var result = await Sut().SignInToFollow(pageId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/ConfirmFollowPage.cshtml", view.ViewName);
        Assert.Equal(pageId, Assert.IsType<FollowPageViewModel>(view.Model).PageId);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task SignInToFollow_SignedIn_WithAForgedValue_FollowsNothing_AndAsksFirst()
    {
        var pageId = Guid.NewGuid();
        _joinIntents.Issue(_session, ListJoinIntents.PageSubject(pageId));

        var result = await Sut().SignInToFollow(pageId, CancellationToken.None, "forged");

        Assert.Equal("~/Views/Notifications/ConfirmFollowPage.cshtml", Assert.IsType<ViewResult>(result).ViewName);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task SignInToFollow_SignedIn_WithAValidValue_FollowsOnce_AndAReplayDoesNothing()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>()).Returns(true);
        var value = _joinIntents.Issue(_session, ListJoinIntents.PageSubject(pageId));
        var sut = Sut();

        var first = await sut.SignInToFollow(pageId, CancellationToken.None, value);
        var second = await sut.SignInToFollow(pageId, CancellationToken.None, value);

        Assert.IsType<SeeOtherRedirectResult>(first);
        Assert.Equal("~/Views/Notifications/ConfirmFollowPage.cshtml", Assert.IsType<ViewResult>(second).ViewName);
        await _subscriptions.Received(1).FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>());
        _welcome.Received(1).TryEnqueue(Arg.Is<PageFollowWelcome>(w => w.UserSub == UserSub && w.PageNodeId == pageId));
    }

    [Fact]
    public async Task SignInToFollow_SignedIn_AValueIssuedForAnotherPage_FollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var value = _joinIntents.Issue(_session, ListJoinIntents.PageSubject(Guid.NewGuid()));

        var result = await Sut().SignInToFollow(pageId, CancellationToken.None, value);

        Assert.IsType<ViewResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task SignInToFollow_SignedOut_Challenges_AndComesBackToTheSameRoute_WithoutWritingTheSession()
    {
        var pageId = Guid.NewGuid();

        var result = await Sut(signedIn: false).SignInToFollow(pageId, CancellationToken.None, "abc+/=");

        var challenge = Assert.IsType<ChallengeResult>(result);
        Assert.Equal($"/notifications/sign-in?page={pageId}&intent=abc%2B%2F%3D", challenge.Properties!.RedirectUri);
        Assert.Empty(_session.Keys);
    }

    // The click: a POST issues the value into this browser's session, then goes to sign in.
    [Fact]
    public async Task StartSignInToFollow_SignedOut_IssuesTheValue_AndChallengesWithItInTheReturnUrl()
    {
        var pageId = Guid.NewGuid();

        var result = await Sut(signedIn: false).StartSignInToFollow(pageId, CancellationToken.None);

        var redirect = Assert.IsType<ChallengeResult>(result).Properties!.RedirectUri!;
        var value = Uri.UnescapeDataString(redirect[(redirect.IndexOf("intent=", StringComparison.Ordinal) + 7)..]);
        Assert.StartsWith($"/notifications/sign-in?page={pageId}&intent=", redirect);
        Assert.True(_joinIntents.TryConsume(_session, ListJoinIntents.PageSubject(pageId), value));
    }

    [Fact]
    public async Task StartSignInToFollow_SignedIn_RedirectsWith303_ToTheReturnUrl()
    {
        var pageId = Guid.NewGuid();

        var result = await Sut().StartSignInToFollow(pageId, CancellationToken.None);

        Assert.StartsWith($"/notifications/sign-in?page={pageId}&intent=", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task StartSignInToFollow_ForAPageThatOffersNoFollow_Returns404_AndIssuesNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut(signedIn: false);
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.StartSignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public void StartSignInToFollow_IsAnAntiforgeryPost()
    {
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.StartSignInToFollow))!;

        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task FollowPage_CapturesTheOrganisationSnapshotFromTheSignedInClaims()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        await Sut().FollowPage(pageId, CancellationToken.None);

        await _subscriptions.Received(1).FollowPageAsync(
            Arg.Is<SubscriberIdentity>(i =>
                i.Email == "head@school.test" &&
                i.OrganisationName == "Test School" &&
                i.Ukprn == "10001234"),
            pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JoinList_PassesTheSignedInUsersOrganisationSegments()
    {
        OfferTheListOnTheSourcePage();
        _currentUser.OrganisationUrn.Returns("100000");
        _currentUser.OrganisationLaestab.Returns("9334070");
        _currentUser.OrganisationTypeId.Returns("11");

        await Sut().JoinList("ks4", null, CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Is<SubscriberIdentity>(i =>
                i.OrganisationUrn == "100000" &&
                i.OrganisationLaestab == "9334070" &&
                i.OrganisationTypeId == "11"),
            "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task JoinList_BlankOrganisationClaims_BecomeNull()
    {
        OfferTheListOnTheSourcePage();
        _currentUser.OrganisationUrn.Returns(string.Empty);
        _currentUser.OrganisationLaestab.Returns(string.Empty);
        _currentUser.OrganisationTypeId.Returns(string.Empty);

        await Sut().JoinList("ks4", null, CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Is<SubscriberIdentity>(i =>
                i.OrganisationUrn == null &&
                i.OrganisationLaestab == null &&
                i.OrganisationTypeId == null),
            "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
    }

    // ── Redirect behaviour ──────────────────────────────────────────────────


    // Every POST answers 303, so the browser fetches the target with GET whatever the method was.
    [Fact]
    public async Task StopAll_Redirects303ToTheNotificationsPage()
    {
        var result = await Sut().StopAll(CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task LeaveList_RedirectsWith303_ToALocalReturnPath()
    {
        var result = await Sut().LeaveList("a-list", "/guidance/ks4", CancellationToken.None);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData(@"/\evil.example/")]
    public async Task LeaveList_RefusesAnOffsiteReturnPath_AndFallsBackWith303(string hostile)
    {
        var result = await Sut().LeaveList("a-list", hostile, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task RequestFollowPage_WhenSignedIn_Redirects303ToTheSignedInRoute()
    {
        var page = Guid.NewGuid();

        var result = await Sut().RequestFollowPage(page, null, null, null, CancellationToken.None);

        Assert.Equal("/notifications/sign-in?page=" + page, Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task UnfollowPage_Redirects303()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        var result = await Sut().UnfollowPage(pageId, CancellationToken.None);

        Assert.IsType<SeeOtherRedirectResult>(result);
    }
    [Fact]
    public async Task FollowPage_RedirectsBackToThePagesOwnPath()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns(new PageNodeDto
        {
            Id = pageId, Segment = "exclusions", Path = "guidance/exclusions",
            Title = "Exclusions", PageType = "content"
        });

        var result = await Sut().FollowPage(pageId, CancellationToken.None);

        Assert.Equal("/guidance/exclusions", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task FollowPage_AnswersWith303SeeOther_NotA302()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns(new PageNodeDto
        {
            Id = pageId, Segment = "exclusions", Path = "guidance/exclusions",
            Title = "Exclusions", PageType = "content"
        });
        var sut = Sut();

        var result = await sut.FollowPage(pageId, CancellationToken.None);
        await result.ExecuteResultAsync(sut.ControllerContext);

        Assert.Equal(StatusCodes.Status303SeeOther, sut.HttpContext.Response.StatusCode);
        Assert.Equal("/guidance/exclusions", sut.HttpContext.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task UnfollowPage_AnswersWith303SeeOther_NotA302()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns(new PageNodeDto
        {
            Id = pageId, Segment = "exclusions", Path = "guidance/exclusions",
            Title = "Exclusions", PageType = "content"
        });
        var sut = Sut();

        var result = await sut.UnfollowPage(pageId, CancellationToken.None);
        await result.ExecuteResultAsync(sut.ControllerContext);

        Assert.Equal(StatusCodes.Status303SeeOther, sut.HttpContext.Response.StatusCode);
        Assert.Equal("/guidance/exclusions", sut.HttpContext.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task FollowPage_ForAPageThatNoLongerExists_FallsBackToThePreferencesPage()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        var result = await Sut().FollowPage(pageId, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task FollowPage_ForAPageThatOffersNoFollow_Returns404AndFollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.FollowPage(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task SignInToFollow_ForAPageThatOffersNoFollow_Returns404AndFollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.SignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task SignInToFollow_ForAPageThatOffersNoFollow_DoesNotChallengeAVisitorWhoIsSignedOut()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut(signedIn: false);
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.SignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task JoinList_WhenNamesAreNeeded_ShowsTheNameForm_AndNoBanner()
    {
        _subscriptions.JoinListAsync(
                Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(JoinListResult.NamesNeeded);
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        var result = await sut.JoinList("ks4", "/guidance/ks4", CancellationToken.None, SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Contains("JoinList", view.ViewName);
        Assert.Equal("ks4", model.ListKey);
        Assert.True(model.IsSignedIn);
        Assert.Equal(NameCollection.Required, model.NameCollection);
        // The names form posts again, so it keeps the page that offers the list.
        Assert.Equal(SourcePage, model.From);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinList_WhenJoined_ShowsTheBanner()
    {
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        await sut.JoinList("ks4", null, CancellationToken.None, SourcePage);

        Assert.True(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinList_WhenTheListIsClosed_ShowsTheClosedPage_WithNoBannerAndNoRedirect()
    {
        _subscriptions.JoinListAsync(
                Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(JoinListResult.NotJoined);
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        var result = await sut.JoinList("ks4", "/guidance/ks4", CancellationToken.None, SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Contains("JoinList", view.ViewName);
        Assert.True(model.IsClosed);
        Assert.Null(model.ListName);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinList_WhenTheListIsUnknown_ShowsTheNotAvailablePage_WithNoBanner()
    {
        _subscriptions.JoinListAsync(
                Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(JoinListResult.NotJoined);
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        var result = await sut.JoinList("ks4", "/guidance/ks4", CancellationToken.None, SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.False(model.IsClosed);
        Assert.Null(model.ListName);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinList_WhenTheSignInHasNoAddress_ShowsTheNotAvailablePage_WithNoBannerAndNoRedirect()
    {
        _subscriptions.JoinListAsync(
                Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(JoinListResult.NotJoined);
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        var result = await sut.JoinList("ks4", "/guidance/ks4", CancellationToken.None, SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.False(model.IsClosed);
        Assert.Null(model.ListName);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    // A form can be posted from anywhere that has a token, so the POST checks the page again: a
    // list that no published page offers is not joined.
    [Fact]
    public async Task JoinList_WithoutAPageThatOffersTheList_JoinsNothing_AndSaysItIsNotAvailable()
    {
        var sut = Sut();

        var result = await sut.JoinList("ks4", "/guidance/ks4", CancellationToken.None, SourcePage);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.NotOffered);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinList_WithNoSourcePage_JoinsNothing()
    {
        OfferTheListOnTheSourcePage();

        await Sut().JoinList("ks4", null, CancellationToken.None);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task JoinList_WhenSignedOut_Challenges_AndJoinsNothing()
    {
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).JoinList("ks4", null, CancellationToken.None, SourcePage);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
    }

    [Theory]
    [InlineData("https://evil.test/phish")]
    [InlineData("//evil.test/phish")]
    [InlineData("http://evil.test")]
    [InlineData("javascript:alert(1)")]
    public async Task JoinList_RefusesAnOffsiteReturnPath(string hostile)
    {
        // returnPath is the only caller-supplied redirect target in the controller, so it is the
        // only open-redirect surface. Anything that is not a local rooted path falls back.
        OfferTheListOnTheSourcePage("a-list");

        var result = await Sut().JoinList("a-list", hostile, CancellationToken.None, SourcePage);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // The join page posts no return path, only the page that offers the list. The visitor goes back
    // to that page, from its stored path, with the banner.
    [Fact]
    public async Task JoinList_WithNoReturnPath_GoesBackToThePageThatOffersTheList_WithTheBanner()
    {
        OfferTheListOnTheSourcePage("a-list");
        _pageNodes.GetNodeByIdAsync(SourcePage).Returns(new PageNodeDto
        {
            Id = SourcePage, Segment = "ks4", Path = "guidance/ks4", Title = "KS4", PageType = "content"
        });
        var sut = Sut();

        var result = await sut.JoinList("a-list", null, CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.False(string.IsNullOrEmpty(sut.TempData["NotificationBanner"] as string));
    }

    [Fact]
    public async Task JoinList_WithNoReturnPath_AndAPageWithNoStoredPath_GoesToTheNotificationsPage()
    {
        OfferTheListOnTheSourcePage("a-list");
        _pageNodes.GetNodeByIdAsync(SourcePage).Returns((PageNodeDto?)null);

        var result = await Sut().JoinList("a-list", null, CancellationToken.None, SourcePage);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinList_HonoursALocalReturnPath()
    {
        OfferTheListOnTheSourcePage("a-list");

        var result = await Sut().JoinList("a-list", "/guidance/ks4", CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }


    // ── One-click unsubscribe (RFC 8058) ────────────────────────────────────

    [Fact]
    public void TheOneClickUnsubscribePost_IsAnonymousAndSkipsAntiforgery()
    {
        // Required by RFC 8058, not an oversight: a mail provider firing List-Unsubscribe holds no
        // session and cannot carry an antiforgery token. Demanding either would make the button fail
        // silently in Gmail and Outlook. A regression here would be invisible until senders complained.
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.Unsubscribe));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(method.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>());
        Assert.Null(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void ThePreviewLinkPage_IsAnonymous_AndNeedsNoToken()
    {
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.PreviewLink));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.Empty(method.GetParameters());
    }

    [Fact]
    public void ThePreviewLinkPage_RendersItsView_AndAsksSearchEnginesToStayAway()
    {
        var sut = Sut(signedIn: false);

        var result = sut.PreviewLink();

        Assert.IsType<ViewResult>(result);
        Assert.Contains("noindex", sut.Response.Headers["X-Robots-Tag"].ToString());
    }

    [Fact]
    public void TheUnsubscribeConfirmationGet_IsAnonymous()
    {
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.ConfirmUnsubscribe));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
    }

    [Fact]
    public async Task ConfirmUnsubscribe_DoesNotMutate()
    {
        // Mail clients and security scanners prefetch links in messages, so the GET has to be inert.
        _tokens.DescribeAsync("tok", Arg.Any<CancellationToken>()).Returns(new UnsubscribeTarget
        {
            Scope = SubscriberTokenScope.UnsubscribeAll, Description = "all email notifications"
        });

        await Sut(signedIn: false).ConfirmUnsubscribe("tok", CancellationToken.None);

        await _tokens.DidNotReceiveWithAnyArgs().RedeemAsync(default!, default);
    }

    [Fact]
    public async Task Unsubscribe_WithAValidToken_Returns200()
    {
        // A non-2xx tells a mail provider the unsubscribe failed. It may keep showing the button or
        // flag the sender.
        _tokens.RedeemAsync("tok", Arg.Any<CancellationToken>()).Returns(true);

        var result = await Sut(signedIn: false).Unsubscribe("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.True(Assert.IsType<UnsubscribedViewModel>(view.Model).Succeeded);
        Assert.Null(view.StatusCode);
    }

    // ── How often ───────────────────────────────────────────────────────────

    [Fact]
    public async Task SetCadence_RequiresSignIn()
    {
        var result = await Sut(signedIn: false).SetCadence("Daily", CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().SetCadenceAsync(default!, default!, default);
    }

    [Fact]
    public async Task SetCadence_Redirects303WithABanner()
    {
        _subscriptions.SetCadenceAsync(UserSub, "Daily", Arg.Any<CancellationToken>()).Returns(true);
        var sut = Sut();

        var result = await sut.SetCadence("Daily", CancellationToken.None);
        await result.ExecuteResultAsync(sut.ControllerContext);

        Assert.Equal(StatusCodes.Status303SeeOther, sut.HttpContext.Response.StatusCode);
        Assert.Equal("/notifications", sut.HttpContext.Response.Headers.Location.ToString());
        Assert.Equal("Your email preference has been saved.", sut.TempData["NotificationBanner"]);
    }

    [Fact]
    public async Task SetCadence_NothingSaved_ShowsNoBanner()
    {
        _subscriptions.SetCadenceAsync(UserSub, "Hourly", Arg.Any<CancellationToken>()).Returns(false);
        var sut = Sut();

        await sut.SetCadence("Hourly", CancellationToken.None);

        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Theory]
    [InlineData(nameof(NotificationsController.SetCadence))]
    [InlineData(nameof(NotificationsController.SetCadenceFromPreferences))]
    public void SetCadence_HasAntiforgery(string action)
    {
        var method = typeof(NotificationsController).GetMethod(action)!;

        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
    }

    [Fact]
    public async Task TokenSetCadence_ValidToken_SavesAndGoesBackToThePreferencesPage()
    {
        _tokenPreferences.SetCadenceAsync("tok", "Weekly", Arg.Any<CancellationToken>()).Returns(true);
        var sut = Sut(signedIn: false);

        var result = await sut.SetCadenceFromPreferences("tok", "Weekly", CancellationToken.None);
        await result.ExecuteResultAsync(sut.ControllerContext);

        Assert.Equal(StatusCodes.Status303SeeOther, sut.HttpContext.Response.StatusCode);
        Assert.Equal("Your email preference has been saved.", sut.TempData["NotificationBanner"]);
    }

    [Fact]
    public async Task TokenSetCadence_InvalidToken_ShowsTheNoLongerValidPage()
    {
        // The redirect lands on the preferences page, which renders the "link has expired" page for
        // a token it cannot open. No banner says anything was saved.
        _tokenPreferences.SetCadenceAsync("bad", "Daily", Arg.Any<CancellationToken>()).Returns(false);
        var sut = Sut(signedIn: false);

        var result = await sut.SetCadenceFromPreferences("bad", "Daily", CancellationToken.None);

        var redirect = Assert.IsType<DfE.CheckPerformanceData.Web.Common.SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/preferences/bad", redirect.Url);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    // The POST only redirects. The page it lands on carries the token and the person's choices,
    // so that page is the one that must not stay in a cache.
    [Fact]
    public void TokenSetCadence_IsAnonymous_ChecksTheAntiforgeryToken_AndLandsOnANoStorePage()
    {
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.SetCadenceFromPreferences))!;
        var landing = typeof(NotificationsController).GetMethod(nameof(NotificationsController.TokenPreferences))!;

        Assert.NotNull(method.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(landing.GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task Index_PassesTheSendTimeText()
    {
        _subscriptions.GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>())
            .Returns(new SubscriptionPreferences { Pages = [], Lists = [], HasAnySubscription = true });
        _sendTime.GetAsync().Returns(new DigestSendTimeText("at 8am", "on Mondays at 8am"));

        var result = await Sut().Index(CancellationToken.None);

        var model = Assert.IsType<NotificationPreferencesViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("at 8am", model.SendTime.Daily);
        Assert.Equal("on Mondays at 8am", model.SendTime.Weekly);
    }

    [Theory]
    [InlineData(8, 1, "at 8am", "on Mondays at 8am")]
    [InlineData(0, 7, "at midnight", "on Sundays at midnight")]
    [InlineData(12, 3, "at midday", "on Wednesdays at midday")]
    [InlineData(15, 5, "at 3pm", "on Fridays at 3pm")]
    [InlineData(24, 0, "at 8am", "on Mondays at 8am")]
    [InlineData(-1, 8, "at 8am", "on Mondays at 8am")]
    public void SendTimeText_FormatsTheLondonHourAndWeekday(int hour, int weekday, string daily, string weekly)
    {
        var text = DigestSendTimeText.From(hour, weekday);

        Assert.Equal(daily, text.Daily);
        Assert.Equal(weekly, text.Weekly);
    }

    [Fact]
    public async Task Unsubscribe_WithAnUnknownToken_Returns404_WithTheSamePage()
    {
        // The page is still the service's own page, so a person who posts the form sees what to do.
        // The status tells a mail client that the link is not valid, so it does not retry.
        _tokens.RedeemAsync("tok", Arg.Any<CancellationToken>()).Returns(false);

        var result = await Sut(signedIn: false).Unsubscribe("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.False(Assert.IsType<UnsubscribedViewModel>(view.Model).Succeeded);
        Assert.Equal(StatusCodes.Status404NotFound, view.StatusCode);
    }

    [Fact]
    public void TheOneClickUnsubscribePost_TakesOnlyTheTokenFromTheRoute()
    {
        // A mail client sends an empty body or "List-Unsubscribe=One-Click". The action must not
        // need anything from the body, a cookie or a session.
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.Unsubscribe))!;

        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();

        Assert.Equal([typeof(string), typeof(CancellationToken)], parameters);
        Assert.Equal("unsubscribe/{token}", method.GetCustomAttribute<HttpPostAttribute>()!.Template);
    }

    [Fact]
    public async Task ConfirmUnsubscribe_ForAnUnknownToken_RendersTheSamePageAsAnExpiredOne()
    {
        // Distinguishing them would make the endpoint an oracle for guessing valid tokens.
        _tokens.DescribeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((UnsubscribeTarget?)null);

        var result = await Sut(signedIn: false).ConfirmUnsubscribe("nonsense", CancellationToken.None);

        var model = Assert.IsType<UnsubscribeViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Target);
    }

    [Fact]
    public async Task ConfirmUnsubscribe_ForAUsedToken_RendersTheSameGenericPageAsAnUnknownOne()
    {
        // A used link must look like an unknown one, or the page tells a visitor which tokens were real.
        _tokens.DescribeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new UnsubscribeTarget { Scope = SubscriberTokenScope.UnsubscribeAll, Description = "Exclusions", AlreadyUnsubscribed = true });

        var result = await Sut(signedIn: false).ConfirmUnsubscribe("used", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/Unsubscribe.cshtml", view.ViewName);
        Assert.Null(Assert.IsType<UnsubscribeViewModel>(view.Model).Target);
        Assert.Null(view.StatusCode);
    }

    [Fact]
    public async Task ConfirmUnsubscribe_ForAValidToken_ChangesNothing()
    {
        _tokens.DescribeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new UnsubscribeTarget { Scope = SubscriberTokenScope.UnsubscribeAll, Description = "Exclusions" });

        var result = await Sut(signedIn: false).ConfirmUnsubscribe("good", CancellationToken.None);

        Assert.NotNull(Assert.IsType<UnsubscribeViewModel>(Assert.IsType<ViewResult>(result).Model).Target);
        await _tokens.DidNotReceive().RedeemAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }


    // ── Open mailing-list signup ────────────────────────────────────────────

    [Fact]
    public async Task RequestJoinList_ForAnAcceptedRequest_AlwaysRendersTheSameCheckYourEmailPage()
    {
        // The response must not differ for a new address, one with a confirmation already pending,
        // or one already on the list — otherwise the form tests whether somebody is a subscriber.
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        _openSignup.RequestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.Accepted);

        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false)
            .RequestJoinList("ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("CheckYourEmail", view.ViewName);
    }

    [Fact]
    public async Task RequestJoinList_PassesTypedNames()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Optional
        });
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.Accepted);

        AllowOpenSignupFromTheSourcePage();

        await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _openSignup.Received(1).RequestAsync(
            "someone@example.test", "ks4", Arg.Any<string>(),
            Arg.Is<SubscriberNames?>(n => n!.First == "Zebedee" && n.Last == "Quennell"),
            Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task JoinList_PassesFromWhenThePageOffersTheList()
    {
        OfferTheListOnTheSourcePage();

        await Sut().JoinList("ks4", null, CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(),
            SourcePage);
    }

    [Fact]
    public async Task JoinListWithNames_PassesFrom()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        OfferTheListOnTheSourcePage();

        await Sut().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(),
            SourcePage);
    }

    private void PublishTheSourcePageAt(string path) =>
        _pageNodes.GetNodeByIdAsync(SourcePage).Returns(new PageNodeDto
        {
            Id = SourcePage, Segment = "ks4", Path = path, Title = "KS4", PageType = "content"
        });

    private void ActiveNamesList() =>
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });

    [Fact]
    public async Task JoinListPage_BackFromSignIn_GoesBackToThePageThatOffersTheList()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/ks4");
        var value = _joinIntents.Issue(_session, "ks4");

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_GoesBackToThePageThatOffersTheList()
    {
        ActiveNamesList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/ks4");

        var result = await Sut().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_WithNoSourcePage_GoesToThePreferencesPage()
    {
        ActiveNamesList();
        _sourceCheck.OffersListAsync(null, "ks4", Arg.Any<CancellationToken>()).Returns(true);

        var result = await Sut().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_FromAPageThatIsNotPublished_GoesToThePreferencesPage()
    {
        ActiveNamesList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/draft");
        var sut = Sut();
        _sourceCheck.IsPublishedPageAsync(SourcePage, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_WhenTheListIsClosed_ShowsTheClosedPage()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });
        var sut = Sut();

        var result = await sut.JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsClosed);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
        await _subscriptions.DidNotReceive().JoinListAsync(
            Arg.Any<SubscriberIdentity>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(),
            Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task RequestJoinList_PassesTheSourcePageThatAllowsTheForm()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Optional
        });
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(),
                Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.Accepted);
        AllowOpenSignupFromTheSourcePage();

        await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", null, null, CancellationToken.None, SourcePage);

        await _openSignup.Received(1).RequestAsync(
            "someone@example.test", "ks4", Arg.Any<string>(), Arg.Any<SubscriberNames?>(),
            Arg.Any<CancellationToken>(), SourcePage);
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9")]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7")]
    public async Task RequestJoinList_GivesTheServiceOneClientKeyForOneNetwork(string first, string second)
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.None
        });
        var keys = new List<string>();
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Do<string>(keys.Add), Arg.Any<SubscriberNames?>(),
                Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.Accepted);
        AllowOpenSignupFromTheSourcePage();

        foreach (var address in new[] { first, second })
        {
            var sut = Sut(signedIn: false);
            sut.HttpContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(address);
            await sut.RequestJoinList("ks4", "someone@example.test", null, null, CancellationToken.None, SourcePage);
        }

        Assert.Equal(2, keys.Count);
        Assert.Equal(keys[0], keys[1]);
    }

    [Fact]
    public async Task RequestJoinList_InvalidName_ReRendersWithFieldErrors()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.InvalidName);

        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", null, null, CancellationToken.None, SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Equal(OpenSignupOutcome.InvalidName, model.Outcome);
        Assert.NotEmpty(model.NameErrors);
    }

    [Fact]
    public async Task RequestJoinList_InvalidName_SetsNoStoreOnTheReRender()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.InvalidName);

        AllowOpenSignupFromTheSourcePage();
        var sut = Sut(signedIn: false);

        await sut.RequestJoinList("ks4", "someone@example.test", null, null, CancellationToken.None, SourcePage);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(OpenSignupOutcome.InvalidAddress)]
    [InlineData(OpenSignupOutcome.RateLimited)]
    [InlineData(OpenSignupOutcome.NoSuchList)]
    public async Task RequestJoinList_ForARefusedRequest_ReturnsToTheFormWithTheReason(OpenSignupOutcome outcome)
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        _openSignup.RequestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(outcome);

        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList("ks4", "nope", cancellationToken: CancellationToken.None, from: SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("JoinList", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Equal(outcome, model.Outcome);
        // The re-rendered form posts again, so it has to keep the page it came from.
        Assert.Equal(SourcePage, model.From);
    }

    // ── Who may give an address ─────────────────────────────────────────────
    //
    // The address form is offered only when the page the visitor came from has a published Email
    // sign-up widget for this list with "Only people signed in" unticked. Otherwise the visitor is
    // told to sign in. IOpenSignupSourceCheck makes the decision; these tests pin the wiring.

    private void ActiveList() =>
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });

    [Fact]
    public async Task JoinListPage_SignedOut_FromAPageTheCheckRefuses_OffersSignInOnly()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        await _sourceCheck.Received(1).AllowsOpenListSignupAsync(SourcePage, "ks4", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JoinListPage_SignedOut_FromAnAllowedPage_OffersTheForm_AndKeepsTheSource()
    {
        ActiveList();
        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.SignInOnly);
        Assert.Equal(SourcePage, model.From);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_FromAPageTheCheckRefuses_SendsNothing_AndOffersSignInOnly()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("JoinList", view.ViewName);
        Assert.True(Assert.IsType<JoinListViewModel>(view.Model).SignInOnly);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_WithNoSourcePage_SendsNothing()
    {
        ActiveList();

        await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None);

        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task JoinListPage_SignedIn_ForAClosedList_DoesNotClaimTheyWereAdded()
    {
        // JoinListAsync silently no-ops for a closed list (SubscriptionService), so claiming success
        // here would be the same "told something that did not happen" defect the anonymous path
        // already avoids for an old link to a closed list.
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });

        var result = await Sut().JoinListPage("ks4", CancellationToken.None);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.IsClosed);
    }

    // ── A signed-in visitor joins only after they ask to ────────────────────
    //
    // A GET never joins on its own. A link from another site can open the join page in a signed-in
    // browser, so the page asks first, and the join is a POST with an antiforgery token. The one
    // exception is the return from a sign-in that this site started: the join page issued a
    // one-time value with its sign-in link, and only that value joins on the way back.

    [Fact]
    public async Task JoinListPage_SignedIn_ShowsTheJoinThisListPage_AndJoinsNothing()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        var result = await sut.JoinListPage("ks4", CancellationToken.None, SourcePage);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("JoinList", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.ConfirmJoin);
        Assert.Equal("KS4 updates", model.ListName);
        Assert.Equal(SourcePage, model.From);
        Assert.Equal("head@school.test", model.Email);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinListPage_SignedIn_ShowsTheSignedInPersonsAddress_SoItIsNoStore()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        var sut = Sut();

        await sut.JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        Assert.NotNull(typeof(NotificationsController).GetMethod(nameof(NotificationsController.JoinListPage))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task JoinListPage_SignedIn_WithAWrongValue_ShowsTheJoinThisListPage_AndJoinsNothing()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        _joinIntents.Issue(_session, "ks4");

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: "forged");

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ConfirmJoin);
    }

    [Fact]
    public async Task JoinListPage_SignedIn_BackFromTheSignInThisPageStarted_JoinsOnce()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        var value = _joinIntents.Issue(_session, "ks4");
        var sut = Sut();

        var first = await sut.JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);
        var second = await sut.JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Is<SubscriberIdentity>(i => i.UserSub == UserSub), "ks4",
            Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(first).Url);
        Assert.Equal("You have been added to the mailing list.", sut.TempData["NotificationBanner"]);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(second).Model).ConfirmJoin);
    }

    [Fact]
    public async Task JoinListPage_SignedIn_BackFromSignIn_WhenNamesAreNeeded_ShowsTheNamesForm_AndNoBanner()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        OfferTheListOnTheSourcePage();
        _subscriptions.JoinListAsync(
                Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(JoinListResult.NamesNeeded);
        var value = _joinIntents.Issue(_session, "ks4");
        var sut = Sut();

        var result = await sut.JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsSignedIn);
        Assert.False(model.ConfirmJoin);
        Assert.Equal(SourcePage, model.From);
        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task JoinListPage_SignedIn_BackFromSignIn_ForAListNoPageOffers_JoinsNothing()
    {
        ActiveList();
        var value = _joinIntents.Issue(_session, "ks4");

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).NotOffered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinListPage_SignedIn_WithoutAPageThatOffersTheList_SaysItIsNotAvailable(bool withSource)
    {
        ActiveList();

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, withSource ? SourcePage : null);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.NotOffered);
        Assert.Null(model.ListName);
        Assert.False(model.ConfirmJoin);
        Assert.Null(model.Email);
    }

    [Fact]
    public async Task JoinListPage_SignedIn_AlreadyOnTheList_GoesToTheirPreferences_AndJoinsNothing()
    {
        var listId = Guid.NewGuid();
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = listId, Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        OfferTheListOnTheSourcePage();
        _reader.IsOnListAsync(UserSub, listId, Arg.Any<CancellationToken>()).Returns(true);

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Equal(nameof(NotificationsController.Index), Assert.IsType<RedirectToActionResult>(result).ActionName);
        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
    }

    // The join page issues nothing on a GET: a crawler would otherwise make a session row per hit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinListPage_SignedOut_WritesNothingToTheSession(bool openForm)
    {
        ActiveList();
        if (openForm) AllowOpenSignupFromTheSourcePage();

        await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_ForAClosedList_WritesNothingToTheSession()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });

        await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Empty(_session.Keys);
    }

    // A ticked widget sends "signIn" so the visitor sees the sign-in page, even when the same page
    // also has an unticked widget for the list.
    [Fact]
    public async Task JoinListPage_SignedOut_AskedForTheSignInPage_OffersSignInOnly_EvenFromAnOpenPage()
    {
        ActiveList();
        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage, signIn: true);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        Assert.Equal(SourcePage, model.From);
    }

    // The click: a POST issues the value into this browser's session, then goes to sign in.
    [Fact]
    public async Task StartSignInToJoinList_SignedOut_IssuesTheValue_AndChallengesWithItInTheReturnUrl()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

        var redirect = Assert.IsType<ChallengeResult>(result).Properties!.RedirectUri!;
        Assert.StartsWith($"/notifications/lists/ks4/join?from={SourcePage}&intent=", redirect);
        var value = Uri.UnescapeDataString(redirect[(redirect.IndexOf("intent=", StringComparison.Ordinal) + 7)..]);
        Assert.True(_joinIntents.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public async Task StartSignInToJoinList_SignedIn_RedirectsWith303_ToTheJoinPage()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut().StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

        Assert.StartsWith($"/notifications/lists/ks4/join?from={SourcePage}&intent=", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task StartSignInToJoinList_ForAClosedOrMissingList_IssuesNothing_AndShowsTheJoinPage()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);

        var result = await Sut(signedIn: false).StartSignInToJoinList("ks4", null, CancellationToken.None);

        Assert.Equal("/notifications/lists/ks4/join", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public void StartSignInToJoinList_IsAnAntiforgeryPost()
    {
        var method = typeof(NotificationsController).GetMethod(nameof(NotificationsController.StartSignInToJoinList))!;

        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void SignInToJoinList_Get_SetsNoStoreOnTheRedirect()
    {
        var sut = Sut(signedIn: false);

        sut.SignInToJoinList("ks4", SourcePage);

        Assert.Single(sut.Response.Headers.CacheControl);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    // The GET route is kept for old links. It never issues a value and never asks the identity
    // provider: it shows the join page.
    [Fact]
    public void SignInToJoinList_Get_OnlyShowsTheJoinPage()
    {
        var result = Sut(signedIn: false).SignInToJoinList("ks4 list", SourcePage);

        Assert.Equal($"/notifications/lists/ks4%20list/join?from={SourcePage}", Assert.IsType<LocalRedirectResult>(result).Url);
        Assert.Empty(_session.Keys);
    }

    // A link from another site carries no value this browser was given, so the return from sign-in
    // shows the page that asks.
    [Fact]
    public async Task AForgedJoinLink_ShowsTheJoinThisListPage_AndJoinsNothing()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: "forged");

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ConfirmJoin);
    }

    [Fact]
    public void TheJoinThisListPage_IsAGet_AndTheJoinIsAPostWithAntiforgery()
    {
        var page = typeof(NotificationsController).GetMethod(nameof(NotificationsController.JoinListPage))!;
        Assert.NotNull(page.GetCustomAttribute<HttpGetAttribute>());
        var join = typeof(NotificationsController).GetMethod(nameof(NotificationsController.JoinList))!;
        Assert.NotNull(join.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(join.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        var names = typeof(NotificationsController).GetMethod(nameof(NotificationsController.JoinListWithNames))!;
        Assert.NotNull(names.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task JoinListWithNames_ValidNames_JoinsWithThemAndRedirects()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        OfferTheListOnTheSourcePage();

        var result = await Sut().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Any<SubscriberIdentity>(), "ks4",
            Arg.Is<SubscriberNames?>(n => n!.First == "Zebedee" && n.Last == "Quennell"),
            Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        Assert.IsType<SeeOtherRedirectResult>(result);
    }

    [Fact]
    public async Task JoinListWithNames_BlankNames_ReRendersWithFieldErrors_AndDoesNotJoin()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });
        OfferTheListOnTheSourcePage();

        var result = await Sut().JoinListWithNames("ks4", null, null, CancellationToken.None, SourcePage);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotEmpty(model.NameErrors);
        Assert.True(model.IsSignedIn);
        Assert.Equal(SourcePage, model.From);
    }

    [Fact]
    public async Task JoinListWithNames_WithoutAPageThatOffersTheList_JoinsNothing()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });

        var result = await Sut().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).NotOffered);
    }

    [Fact]
    public async Task JoinListPage_ForAnUnknownList_OffersNoForm()
    {
        _reader.GetListByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);

        var result = await Sut(signedIn: false).JoinListPage("nope", CancellationToken.None);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.False(model.IsClosed);
    }

    [Fact]
    public async Task JoinListPage_ForAClosedList_OffersNoForm_AndSaysTheListIsClosed()
    {
        // The list exists — GetListByKeyAsync does not filter on IsActive — so ListName must be
        // cleared explicitly rather than by the list being missing, the same way the send path
        // (FindActiveListAsync) already refuses a closed list.
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.IsClosed);
    }

    [Fact]
    public async Task RequestJoinList_ForAClosedList_OffersNoForm()
    {
        // The send path already refuses a closed list (NoSuchList), but the page rendered back to
        // the visitor must not still carry the list's name — that would render the live form again
        // with no explanation of what went wrong.
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });
        _openSignup.RequestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.NoSuchList);

        var result = await Sut(signedIn: false).RequestJoinList("ks4", "someone@example.test", cancellationToken: CancellationToken.None);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.IsClosed);
    }

    [Fact]
    public void TheOpenSignupEndpoints_AreAnonymous_ButThePostStillValidatesAntiforgery()
    {
        // Unlike the RFC 8058 unsubscribe POST, this one is submitted by a browser from our own
        // form, so there is no reason to drop the token — and dropping it would make the endpoint
        // usable cross-site to spray confirmation emails.
        var post = typeof(NotificationsController).GetMethod(nameof(NotificationsController.RequestJoinList));
        Assert.NotNull(post);
        Assert.NotNull(post!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // ── Antiforgery ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(NotificationsController.FollowPage))]
    [InlineData(nameof(NotificationsController.UnfollowPage))]
    [InlineData(nameof(NotificationsController.JoinList))]
    [InlineData(nameof(NotificationsController.LeaveList))]
    [InlineData(nameof(NotificationsController.StopAll))]
    [InlineData(nameof(NotificationsController.DoConfirmSignup))]
    [InlineData(nameof(NotificationsController.RequestFollowPage))]
    [InlineData(nameof(NotificationsController.StopPageFromPreferences))]
    [InlineData(nameof(NotificationsController.LeaveListFromPreferences))]
    public void EveryMutatingPost_ValidatesTheAntiforgeryToken(string actionName)
    {
        var method = typeof(NotificationsController).GetMethod(actionName);
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // ── Confirming a mailing-list signup ────────────────────────────────────

    [Fact]
    public async Task ConfirmSignup_Get_NeverCallsConfirm_OnlyPreview()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));

        var result = await Sut(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ConfirmSignupViewModel>(view.Model);
        Assert.True(model.Valid);
        Assert.Equal("KS4 updates", model.ListName);
        Assert.Equal("Zebedee", model.FirstName);
        Assert.Equal("Quennell", model.LastName);
        await _openSignup.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default, default, default);
    }

    [Fact]
    public async Task ConfirmSignup_Get_ForAnUnknownToken_RendersTheInvalidPage_WithoutCallingConfirm()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns((ConfirmSignupPreview?)null);

        var result = await Sut(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ConfirmSignupViewModel>(view.Model);
        Assert.False(model.Valid);
        await _openSignup.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default, default, default);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_OnSuccess_RedirectsToTheConfirmedPage_CarryingTheOutcome()
    {
        _openSignup.ConfirmAsync("tok", "Florence", "Nightingale", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(
                ConfirmSignupResult.Confirmed,
                new MailingListDto { Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true },
                []));
        var sut = Sut(signedIn: false);

        var result = await sut.DoConfirmSignup("tok", "Florence", "Nightingale", CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/confirmed", redirect.Url);
        Assert.Equal("KS4 updates", sut.TempData["ConfirmedListName"]);
        Assert.Equal(true, sut.TempData["ConfirmedSuccess"]);
    }

    [Fact]
    public void SignupConfirmed_AfterASuccessfulConfirm_RendersTheConfirmedPage()
    {
        var sut = Sut(signedIn: false);
        sut.TempData["ConfirmedListName"] = "KS4 updates";
        sut.TempData["ConfirmedSuccess"] = true;

        var result = sut.SignupConfirmed();

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.Confirmed);
        Assert.Equal("KS4 updates", model.ListName);
    }

    [Fact]
    public void SignupConfirmed_VisitedDirectly_RendersTheNoLongerValidState()
    {
        var result = Sut(signedIn: false).SignupConfirmed();

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.False(model.Confirmed);
        Assert.Null(model.ListName);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_WithAnInvalidName_ReRendersTheEditableForm_WithTheEnteredValues()
    {
        var errors = new List<NameFieldError> { new("FirstName", "First name must only include letters") };
        _openSignup.ConfirmAsync("tok", "<script>", null, Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(ConfirmSignupResult.InvalidName, null, errors));
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));

        var result = await Sut(signedIn: false).DoConfirmSignup("tok", "<script>", null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ConfirmSignupViewModel>(view.Model);
        Assert.True(model.Valid);
        Assert.Equal("<script>", model.FirstName);
        Assert.Single(model.NameErrors);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_ForALinkAlreadyUsed_RedirectsWithAnUnconfirmedOutcome()
    {
        _openSignup.ConfirmAsync("tok", null, null, Arg.Any<CancellationToken>())
            .Returns(ConfirmSignupOutcome.Invalid);
        var sut = Sut(signedIn: false);

        var result = await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/confirmed", redirect.Url);
        Assert.Equal(false, sut.TempData["ConfirmedSuccess"]);
    }

    // ── Following a page without signing in ─────────────────────────────────

    private void AllowOpenPageFollow(bool askName = false) =>
        _sourceCheck.GetOpenPageFollowAsync(SourcePage, Arg.Any<CancellationToken>())
            .Returns(new OpenPageFollowSource(SourcePage, "KS4 guidance", askName));

    [Fact]
    public void TheFollowPageForm_IsAnonymous_ButItsPostValidatesAntiforgery()
    {
        var get = typeof(NotificationsController).GetMethod(nameof(NotificationsController.FollowPageForm));
        var post = typeof(NotificationsController).GetMethod(nameof(NotificationsController.RequestFollowPage));
        Assert.NotNull(get!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task FollowPageForm_SignedOut_FromAnOpenPage_OffersTheAddressForm()
    {
        AllowOpenPageFollow(askName: true);

        var result = await Sut(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None, name: true);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.SignInOnly);
        Assert.Equal("KS4 guidance", model.PageTitle);
        Assert.True(model.AskName);
        Assert.Equal(SourcePage, model.PageId);
    }

    // The page has a widget that asks for a name, but the visitor came from one that does not.
    [Fact]
    public async Task FollowPageForm_FromAWidgetThatDoesNotAskForAName_ShowsNoNameFields()
    {
        AllowOpenPageFollow(askName: true);

        var result = await Sut(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.AskName);
    }

    // Asking for names needs a widget on the published page that asks for them.
    [Fact]
    public async Task FollowPageForm_AskingForNames_OnAPageWhoseWidgetsDoNotAsk_ShowsNoNameFields()
    {
        AllowOpenPageFollow(askName: false);

        var result = await Sut(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None, name: true);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.AskName);
    }

    [Fact]
    public async Task FollowPageForm_SignedOut_ForAPageTheCheckRefuses_OffersSignInOnly()
    {
        var result = await Sut(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        Assert.Null(model.PageTitle);
    }

    [Fact]
    public async Task FollowPageForm_SignedIn_GoesToTheSignedInFollowRoute()
    {
        var result = await Sut().FollowPageForm(SourcePage, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationsController.SignInToFollow), redirect.ActionName);
        Assert.Equal(SourcePage, redirect.RouteValues!["page"]);
        await _sourceCheck.DidNotReceiveWithAnyArgs().GetOpenPageFollowAsync(default);
    }

    [Fact]
    public async Task RequestFollowPage_SignedOut_FromAnOpenPage_SendsTheConfirmation_AndSaysCheckYourEmail()
    {
        AllowOpenPageFollow(askName: true);
        _openSignup.RequestPageFollowAsync(
                "someone@example.test", Arg.Any<OpenPageFollowSource>(), Arg.Any<string>(),
                Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(OpenSignupOutcome.Accepted);

        var result = await Sut(signedIn: false).RequestFollowPage(
            SourcePage, "someone@example.test", "Sam", "Jones", CancellationToken.None, name: true);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/CheckYourEmail.cshtml", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.ForPage);
        Assert.Equal("KS4 guidance", model.ListName);
        await _openSignup.Received(1).RequestPageFollowAsync(
            "someone@example.test",
            Arg.Is<OpenPageFollowSource>(s => s.PageId == SourcePage && s.AskName),
            Arg.Any<string>(),
            Arg.Is<SubscriberNames?>(n => n!.First == "Sam" && n.Last == "Jones"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestFollowPage_SignedOut_ForAPageTheCheckRefuses_SendsNothing()
    {
        var result = await Sut(signedIn: false).RequestFollowPage(
            SourcePage, "someone@example.test", null, null, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestPageFollowAsync(default!, default!, default!);
    }

    [Theory]
    [InlineData(OpenSignupOutcome.InvalidAddress)]
    [InlineData(OpenSignupOutcome.RateLimited)]
    [InlineData(OpenSignupOutcome.InvalidName)]
    public async Task RequestFollowPage_ForARefusedRequest_ReturnsToTheFormWithTheReason(OpenSignupOutcome outcome)
    {
        AllowOpenPageFollow(askName: true);
        _openSignup.RequestPageFollowAsync(
                Arg.Any<string>(), Arg.Any<OpenPageFollowSource>(), Arg.Any<string>(),
                Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(outcome);

        var result = await Sut(signedIn: false).RequestFollowPage(
            SourcePage, "bad", "1", null, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(outcome, model.Outcome);
        Assert.Equal("bad", model.Email);
        Assert.False(model.SignInOnly);
        Assert.Equal(outcome == OpenSignupOutcome.InvalidName, model.NameErrors.Count > 0);
    }

    [Fact]
    public async Task ConfirmSignup_Get_ForAPageFollow_SaysItIsAboutThePage()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("", "KS4 guidance", NameCollection.None, null, null, SourcePage));

        var result = await Sut(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

        var model = Assert.IsType<ConfirmSignupViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.ForPage);
        Assert.Equal("KS4 guidance", model.ListName);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_ForAPageFollow_CarriesThePageToTheConfirmedPage()
    {
        _openSignup.ConfirmAsync("tok", null, null, Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(ConfirmSignupResult.Confirmed, null, [])
            {
                Page = new ConfirmedPage(SourcePage, "KS4 guidance", "guidance/ks4")
            });
        var sut = Sut(signedIn: false);

        await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        Assert.Equal("KS4 guidance", sut.TempData["ConfirmedListName"]);
        Assert.Equal("/guidance/ks4", sut.TempData["ConfirmedPagePath"]);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(sut.SignupConfirmed()).Model);
        Assert.True(model.Confirmed);
        Assert.True(model.ForPage);
        Assert.Equal("/guidance/ks4", model.PagePath);
    }

    // ── Preferences by link, for a subscriber with no DfE Sign-in account ───

    [Fact]
    public void ThePreferencesByLinkEndpoints_AreAnonymous_AndNotCached()
    {
        foreach (var name in new[]
                 {
                     nameof(NotificationsController.TokenPreferences),
                     nameof(NotificationsController.StopPageFromPreferences),
                     nameof(NotificationsController.LeaveListFromPreferences)
                 })
        {
            var method = typeof(NotificationsController).GetMethod(name);
            Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        }

        Assert.NotNull(typeof(NotificationsController).GetMethod(nameof(NotificationsController.TokenPreferences))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    // The signed-in preference pages list the address, the pages followed and the lists joined,
    // so a shared browser's cache must not keep them, the same as the token page.
    [Theory]
    [InlineData(nameof(NotificationsController.Index))]
    [InlineData(nameof(NotificationsController.ConfirmStopAll))]
    public void SignedInPreferencePages_AreNoStore(string action)
    {
        Assert.NotNull(typeof(NotificationsController).GetMethod(action)!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task TokenPreferences_ForAValidLink_ShowsWhatTheHolderGets()
    {
        var pageId = Guid.NewGuid();
        _tokenPreferences.GetAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new TokenPreferences([new TokenPreferencesPage(pageId, "KS4 guidance", "guidance/ks4")], []));

        var result = await Sut(signedIn: false).TokenPreferences("tok", CancellationToken.None);

        var model = Assert.IsType<TokenPreferencesViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("tok", model.Token);
        Assert.Equal(pageId, Assert.Single(model.Preferences!.Pages).Id);
    }

    [Fact]
    public async Task TokenPreferences_ForAnUnknownLink_ShowsTheNoLongerValidPage()
    {
        var result = await Sut(signedIn: false).TokenPreferences("tok", CancellationToken.None);

        var model = Assert.IsType<TokenPreferencesViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Preferences);
    }

    [Fact]
    public async Task StopPageFromPreferences_StopsThePage_AndGoesBackToThePreferences()
    {
        var pageId = Guid.NewGuid();
        _tokenPreferences.StopPageAsync("tok", pageId, Arg.Any<CancellationToken>()).Returns(true);
        var sut = Sut(signedIn: false);

        var result = await sut.StopPageFromPreferences("tok", pageId, CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/preferences/tok", redirect.Url);
        Assert.Equal("You will no longer get emails about this page.", sut.TempData["NotificationBanner"]);
        await _tokenPreferences.Received(1).StopPageAsync("tok", pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeaveListFromPreferences_ForAnUnknownLink_SaysNothingWasChanged()
    {
        var sut = Sut(signedIn: false);

        var result = await sut.LeaveListFromPreferences("tok", Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Null(sut.TempData["NotificationBanner"]);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_CarriesTheLinkToThePreferences_WhenThereIsOne()
    {
        _openSignup.ConfirmAsync("tok", null, null, Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(ConfirmSignupResult.Confirmed, null, [])
            {
                Page = new ConfirmedPage(SourcePage, "KS4 guidance", "guidance/ks4"),
                ManageToken = "manage-tok"
            });
        var sut = Sut(signedIn: false);

        await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(sut.SignupConfirmed()).Model);
        Assert.Equal("/notifications/preferences/manage-tok", model.ManagePath);
    }

    [Fact]
    public async Task DoConfirmSignup_Post_NeverPutsTheRawPreferencesTokenInTempData()
    {
        // TempData lives in the session store in the database. A live token there would let a
        // reader of the database or a backup open the person's preferences.
        _openSignup.ConfirmAsync("tok", null, null, Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(ConfirmSignupResult.Confirmed, null, [])
            {
                Page = new ConfirmedPage(SourcePage, "KS4 guidance", "guidance/ks4"),
                ManageToken = "manage-tok"
            });
        var sut = Sut(signedIn: false);

        await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        Assert.All(sut.TempData.Values, v => Assert.DoesNotContain("manage-tok", v?.ToString() ?? string.Empty));
    }

    [Theory]
    [InlineData("not-a-protected-value")]
    [InlineData("")]
    public void SignupConfirmed_WithAProtectedTokenThatCannotBeRead_ShowsNoPreferencesLink(string stored)
    {
        var sut = Sut(signedIn: false);
        sut.TempData["ConfirmedListName"] = "KS4 updates";
        sut.TempData["ConfirmedSuccess"] = true;
        sut.TempData["ConfirmedManageToken"] = stored;

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(sut.SignupConfirmed()).Model);

        Assert.True(model.Confirmed);
        Assert.Null(model.ManagePath);
    }

    // ── Spam trap on the two forms a visitor who is not signed in can post ──

    private sealed class CapturingLogger : ILogger<NotificationsController>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task RequestJoinList_WhenTheSpamTrapIsFilled_LooksAccepted_ButCreatesAndSendsNothing()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "bot@example.test", cancellationToken: CancellationToken.None, from: SourcePage,
            website: "http://spam.example");

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("CheckYourEmail", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Equal("KS4 updates", model.ListName);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default);
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.DoesNotContain("bot@example.test", entry.Message);
        Assert.DoesNotContain("spam.example", entry.Message);
    }

    [Fact]
    public async Task RequestJoinList_WhenTheSpamTrapIsFilled_ForAClosedList_AnswersAsTheNormalFormDoes()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });
        _openSignup.RequestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.NoSuchList);
        AllowOpenSignupFromTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "bot@example.test", cancellationToken: CancellationToken.None, from: SourcePage,
            website: "http://spam.example");

        var view = Assert.IsType<ViewResult>(result);
        Assert.DoesNotContain("CheckYourEmail", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.IsClosed);
        Assert.Null(model.ListName);
    }

    [Fact]
    public async Task RequestJoinList_WhenTheSpamTrapIsEmpty_TakesTheNormalPath()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        _openSignup.RequestAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.Accepted);
        AllowOpenSignupFromTheSourcePage();

        await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage, website: "");

        await _openSignup.Received(1).RequestAsync(
            "someone@example.test", "ks4", Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task RequestFollowPage_WhenTheSpamTrapIsFilled_LooksAccepted_ButCreatesAndSendsNothing()
    {
        AllowOpenPageFollow();

        var result = await Sut(signedIn: false).RequestFollowPage(
            SourcePage, "bot@example.test", null, null, CancellationToken.None, website: "http://spam.example");

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/CheckYourEmail.cshtml", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.ForPage);
        Assert.Equal("KS4 guidance", model.ListName);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestPageFollowAsync(default!, default!, default!, default, default);
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.DoesNotContain("bot@example.test", entry.Message);
        Assert.DoesNotContain("spam.example", entry.Message);
    }

    [Fact]
    public async Task RequestFollowPage_WhenTheSpamTrapIsEmpty_TakesTheNormalPath()
    {
        AllowOpenPageFollow();
        _openSignup.RequestPageFollowAsync(
                Arg.Any<string>(), Arg.Any<OpenPageFollowSource>(), Arg.Any<string>(),
                Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(OpenSignupOutcome.Accepted);

        await Sut(signedIn: false).RequestFollowPage(
            SourcePage, "someone@example.test", null, null, CancellationToken.None, website: null);

        await _openSignup.Received(1).RequestPageFollowAsync(
            "someone@example.test", Arg.Any<OpenPageFollowSource>(), Arg.Any<string>(),
            Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>());
        Assert.Empty(_logger.Entries);
    }

    // The confirm page renders the live sign-up token in its form action and the typed names, so the
    // real response header must forbid storing it. These read the header the action itself writes.
    [Fact]
    public async Task ConfirmSignup_Get_SetsNoStoreOnTheResponse()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));
        var sut = Sut(signedIn: false);

        await sut.ConfirmSignup("tok", CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task DoConfirmSignup_Post_WithAnInvalidName_SetsNoStoreOnTheReRender()
    {
        var errors = new List<NameFieldError> { new("FirstName", "First name must only include letters") };
        _openSignup.ConfirmAsync("tok", "<script>", null, Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupOutcome(ConfirmSignupResult.InvalidName, null, errors));
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));
        var sut = Sut(signedIn: false);

        await sut.DoConfirmSignup("tok", "<script>", null, CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    // A page that names a token must not stay in a shared cache, and neither must the redirect that
    // follows a POST to it. Every action that takes the token carries the attribute.
    [Fact]
    public void EveryActionThatTakesAToken_CarriesRequiresNoStore()
    {
        var withoutIt = typeof(NotificationsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(m => m.GetParameters().Any(p => p.Name == "token" && p.ParameterType == typeof(string)))
            .Where(m => !m.IsDefined(typeof(RequiresNoStoreAttribute), inherit: false))
            .Select(m => m.Name)
            .ToList();

        Assert.Empty(withoutIt);
    }

    // ── One check for every way in ──────────────────────────────────────────
    //
    // A signed-in visitor joins with the address DfE Sign-in gives, never a typed one. Somebody who
    // is not signed in sees a list's name, or its form, only from a page that offers the list.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestJoinList_SignedIn_GoesToTheSignedInJoinPage_AndSendsNothingToATypedAddress(bool open)
    {
        ActiveList();
        if (open)
        {
            AllowOpenSignupFromTheSourcePage();
            OfferTheListOnTheSourcePage();
        }

        var result = await Sut().RequestJoinList(
            "ks4", "anyone@elsewhere.test", cancellationToken: CancellationToken.None, from: SourcePage);

        Assert.Equal($"/notifications/lists/ks4/join?from={SourcePage}", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default, default);
        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default, default);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task RequestJoinList_SignedIn_WithTheSpamTrapFilled_StillSendsNothing()
    {
        ActiveList();

        var result = await Sut().RequestJoinList(
            "ks4", "anyone@elsewhere.test", cancellationToken: CancellationToken.None, from: SourcePage, website: "x");

        Assert.IsType<SeeOtherRedirectResult>(result);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_ForAListThePageDoesNotOffer_SendsNothing_AndDoesNotNameTheList()
    {
        ActiveList();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.NotOffered);
        Assert.False(model.SignInOnly);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_ForASignInOnlyList_SendsNothing_AndOffersSignIn()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("KS4 updates", model.ListName);
        Assert.True(model.SignInOnly);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_WhenTheServiceRefuses_ShowsNoListName()
    {
        ActiveList();
        AllowOpenSignupFromTheSourcePage();
        _openSignup.RequestAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(),
                Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(OpenSignupOutcome.NoSuchList);

        var result = await Sut(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(OpenSignupOutcome.NoSuchList, model.Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JoinListPage_SignedOut_ForAListThePageDoesNotOffer_DoesNotNameTheList(bool withSource)
    {
        ActiveList();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, withSource ? SourcePage : null);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ListName);
        Assert.True(model.NotOffered);
        Assert.False(model.SignInOnly);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_ForASignInOnlyList_NamesItAndOffersSignIn()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("KS4 updates", model.ListName);
        Assert.True(model.SignInOnly);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_AskedForTheSignInPage_ForAListThePageDoesNotOffer_DoesNotNameTheList()
    {
        ActiveList();

        var result = await Sut(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage, signIn: true);

        Assert.Null(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ListName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartSignInToJoinList_ForAListThePageDoesNotOffer_IssuesNothing_AndStartsNoSignIn(bool signedIn)
    {
        ActiveList();

        var result = await Sut(signedIn).StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

        Assert.Equal($"/notifications/lists/ks4/join?from={SourcePage}", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task FollowPage_SignedIn_ForAPublishedPageWithNoFollowWidget_FollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.FollowPage(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _sourceCheck.Received(1).OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>());
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task UnfollowPage_ForAPageThatOffersNoFollow_StillStopsTheEmails()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        await sut.UnfollowPage(pageId, CancellationToken.None);

        await _subscriptions.Received(1).UnfollowPageAsync(UserSub, pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnfollowPage_ForAPageThatIsNotPublished_DoesNotRevealItsPath()
    {
        var pageId = Guid.NewGuid();
        var sut = Sut();
        _sourceCheck.IsPublishedPageAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);
        _pageNodes.GetNodeByIdAsync(pageId).Returns(new PageNodeDto
        {
            Id = pageId, Segment = "draft", Path = "guidance/secret-draft", Title = "Draft", PageType = "content"
        });

        var result = await sut.UnfollowPage(pageId, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── Who may call without signing in ─────────────────────────────────────

    // The fallback policy only needs a signed-in user, so each page that works for a visitor has
    // to say so. This pins the whole set: a new anonymous action, or one that loses its attribute
    // (the list confirm and sign-in actions among them), fails here.
    [Fact]
    public void TheAnonymousActions_AreExactlyTheOnesThatServeAVisitor()
    {
        var anonymous = typeof(NotificationsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any())
            .Where(m => m.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>() is not null)
            .Select(m => m.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        string[] expected =
        [
            nameof(NotificationsController.ConfirmSignup),
            nameof(NotificationsController.ConfirmUnsubscribe),
            nameof(NotificationsController.DoConfirmSignup),
            nameof(NotificationsController.FollowPageForm),
            nameof(NotificationsController.JoinListPage),
            nameof(NotificationsController.LeaveListFromPreferences),
            nameof(NotificationsController.PreviewLink),
            nameof(NotificationsController.RequestFollowPage),
            nameof(NotificationsController.RequestJoinList),
            nameof(NotificationsController.SetCadenceFromPreferences),
            nameof(NotificationsController.SignInToFollow),
            nameof(NotificationsController.SignInToJoinList),
            nameof(NotificationsController.SignupConfirmed),
            nameof(NotificationsController.StartSignInToFollow),
            nameof(NotificationsController.StartSignInToJoinList),
            nameof(NotificationsController.StopPageFromPreferences),
            nameof(NotificationsController.TokenPreferences),
            nameof(NotificationsController.Unsubscribe)
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), anonymous);
    }

    // ── Signed out: each action that needs a person asks them to sign in ─────

    [Fact]
    public async Task FollowPage_WhenSignedOut_Challenges_AndFollowsNothing()
    {
        var result = await Sut(signedIn: false).FollowPage(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task UnfollowPage_WhenSignedOut_Challenges_AndUnfollowsNothing()
    {
        var result = await Sut(signedIn: false).UnfollowPage(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().UnfollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task LeaveList_WhenSignedOut_Challenges_AndLeavesNothing()
    {
        var result = await Sut(signedIn: false).LeaveList("ks4", "/guidance", CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().LeaveListAsync(default!, default!, default);
    }

    [Fact]
    public async Task StopAll_WhenSignedOut_Challenges_AndStopsNothing()
    {
        var result = await Sut(signedIn: false).StopAll(CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().UnsubscribeFromEverythingAsync(default!, default);
    }

    [Fact]
    public async Task JoinListWithNames_WhenSignedOut_Challenges_AndJoinsNothing()
    {
        var result = await Sut(signedIn: false).JoinListWithNames("ks4", "Ada", "Lovelace", CancellationToken.None, SourcePage);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default, default);
    }

    // ── Leaving a list from the preferences link ────────────────────────────

    [Fact]
    public async Task LeaveListFromPreferences_ForAKnownLink_LeavesThatList_AndSaysSo()
    {
        var listId = Guid.NewGuid();
        _tokenPreferences.LeaveListAsync("tok", listId, Arg.Any<CancellationToken>()).Returns(true);
        var sut = Sut(signedIn: false);

        var result = await sut.LeaveListFromPreferences("tok", listId, CancellationToken.None);

        Assert.Equal("/notifications/preferences/tok", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Equal("You have left the mailing list.", sut.TempData["NotificationBanner"]);
        await _tokenPreferences.Received(1).LeaveListAsync("tok", listId, Arg.Any<CancellationToken>());
    }

    // ── The name the person signed in with ──────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FollowPage_PassesTheSignedInGivenAndFamilyNameToTheSubscriber(bool shortClaimNames)
    {
        var pageId = Guid.NewGuid();
        SubscriberIdentity? seen = null;
        _subscriptions.FollowPageAsync(Arg.Do<SubscriberIdentity>(i => seen = i), pageId, Arg.Any<CancellationToken>())
            .Returns(true);
        var sut = Sut(
            givenName: shortClaimNames ? null : "Ada", familyName: shortClaimNames ? null : "Lovelace");
        if (shortClaimNames)
        {
            ((ClaimsIdentity)sut.User.Identity!).AddClaim(new Claim("given_name", "Ada"));
            ((ClaimsIdentity)sut.User.Identity!).AddClaim(new Claim("family_name", "Lovelace"));
        }

        await sut.FollowPage(pageId, CancellationToken.None);

        Assert.NotNull(seen);
        Assert.Equal("Ada", seen!.FirstName);
        Assert.Equal("Lovelace", seen.LastName);
    }

    [Fact]
    public async Task FollowPage_WithNoNameClaims_PassesNoName()
    {
        var pageId = Guid.NewGuid();
        SubscriberIdentity? seen = null;
        _subscriptions.FollowPageAsync(Arg.Do<SubscriberIdentity>(i => seen = i), pageId, Arg.Any<CancellationToken>())
            .Returns(true);

        await Sut().FollowPage(pageId, CancellationToken.None);

        Assert.Null(seen!.FirstName);
        Assert.Null(seen.LastName);
    }

    // Every action here can show or change a person's follows or address, so each one marks its
    // response no-store. There is no exemption: the old sign-in link redirects to the join page,
    // and its query string can carry the list and page the visitor came from.
    [Fact]
    public void EveryAction_IsMarkedNoStore()
    {
        var missing = typeof(NotificationsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(m => m.GetCustomAttribute<RequiresNoStoreAttribute>() is null)
            .Select(m => m.Name)
            .OrderBy(n => n)
            .ToList();

        Assert.Empty(missing);
    }
}
