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

// The controller for following a page. Its two standing rules: every action resolves the subscriber from the
// caller's OWN subject claim, never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationPageFollowControllerTests : NotificationControllerTestBase
{
    [Fact]
    public async Task FollowPage_ForANewFollow_QueuesTheWelcomeEmail_AndDoesNotWaitForIt()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(true);

        await PageFollow().FollowPage(pageId, CancellationToken.None);

        _welcome.Received(1).TryEnqueue(Arg.Is<PageFollowWelcome>(w => w.UserSub == UserSub && w.PageNodeId == pageId));
    }

    [Fact]
    public async Task FollowPage_WhenTheWelcomeQueueIsFull_StillFollows_AndLogsIdsOnly()
    {
        var pageId = Guid.NewGuid();
        _subscriptions.FollowPageAsync(Arg.Any<SubscriberIdentity>(), pageId, Arg.Any<CancellationToken>())
            .Returns(true);
        var sut = PageFollow();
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

        await PageFollow().FollowPage(pageId, CancellationToken.None);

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
        var sut = PageFollow();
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
        var sut = PageFollow();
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
        var sut = PageFollow();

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

        await PageFollow().SignInToFollow(pageId, CancellationToken.None, intent);

        _welcome.Received(1).TryEnqueue(Arg.Is<PageFollowWelcome>(w => w.UserSub == UserSub && w.PageNodeId == pageId));
    }

    // A GET alone never follows. A link on another site can open this route in a signed-in
    // browser, and that browser holds no one-time value.
    [Fact]
    public async Task SignInToFollow_SignedIn_WithNoValue_FollowsNothing_SendsNothing_AndAsksFirst()
    {
        var pageId = Guid.NewGuid();

        var result = await PageFollow().SignInToFollow(pageId, CancellationToken.None);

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

        var result = await PageFollow().SignInToFollow(pageId, CancellationToken.None, "forged");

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
        var sut = PageFollow();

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

        var result = await PageFollow().SignInToFollow(pageId, CancellationToken.None, value);

        Assert.IsType<ViewResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task SignInToFollow_SignedOut_Challenges_AndComesBackToTheSameRoute_WithoutWritingTheSession()
    {
        var pageId = Guid.NewGuid();

        var result = await PageFollow(signedIn: false).SignInToFollow(pageId, CancellationToken.None, "abc+/=");

        var challenge = Assert.IsType<ChallengeResult>(result);
        Assert.Equal($"/notifications/sign-in?page={pageId}&intent=abc%2B%2F%3D", challenge.Properties!.RedirectUri);
        Assert.Empty(_session.Keys);
    }

    // The click: a POST issues the value into this browser's session, then goes to sign in.
    [Fact]
    public async Task StartSignInToFollow_SignedOut_IssuesTheValue_AndChallengesWithItInTheReturnUrl()
    {
        var pageId = Guid.NewGuid();

        var result = await PageFollow(signedIn: false).StartSignInToFollow(pageId, CancellationToken.None);

        var redirect = Assert.IsType<ChallengeResult>(result).Properties!.RedirectUri!;
        var value = Uri.UnescapeDataString(redirect[(redirect.IndexOf("intent=", StringComparison.Ordinal) + 7)..]);
        Assert.StartsWith($"/notifications/sign-in?page={pageId}&intent=", redirect);
        Assert.True(_joinIntents.TryConsume(_session, ListJoinIntents.PageSubject(pageId), value));
    }

    [Fact]
    public async Task StartSignInToFollow_SignedIn_RedirectsWith303_ToTheReturnUrl()
    {
        var pageId = Guid.NewGuid();

        var result = await PageFollow().StartSignInToFollow(pageId, CancellationToken.None);

        Assert.StartsWith($"/notifications/sign-in?page={pageId}&intent=", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task StartSignInToFollow_ForAPageThatOffersNoFollow_Returns404_AndIssuesNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = PageFollow(signedIn: false);
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.StartSignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public void StartSignInToFollow_IsAnAntiforgeryPost()
    {
        var method = typeof(NotificationPageFollowController).GetMethod(nameof(NotificationPageFollowController.StartSignInToFollow))!;

        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task FollowPage_CapturesTheOrganisationSnapshotFromTheSignedInClaims()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        await PageFollow().FollowPage(pageId, CancellationToken.None);

        await _subscriptions.Received(1).FollowPageAsync(
            Arg.Is<SubscriberIdentity>(i =>
                i.Email == "head@school.test" &&
                i.OrganisationName == "Test School" &&
                i.Ukprn == "10001234"),
            pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestFollowPage_WhenSignedIn_Redirects303ToTheSignedInRoute()
    {
        var page = Guid.NewGuid();

        var result = await PageFollow().RequestFollowPage(page, null, null, null, CancellationToken.None);

        Assert.Equal("/notifications/sign-in?page=" + page, Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task UnfollowPage_Redirects303()
    {
        var pageId = Guid.NewGuid();
        _pageNodes.GetNodeByIdAsync(pageId).Returns((PageNodeDto?)null);

        var result = await PageFollow().UnfollowPage(pageId, CancellationToken.None);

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

        var result = await PageFollow().FollowPage(pageId, CancellationToken.None);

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
        var sut = PageFollow();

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
        var sut = PageFollow();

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

        var result = await PageFollow().FollowPage(pageId, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task FollowPage_ForAPageThatOffersNoFollow_Returns404AndFollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = PageFollow();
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
        var sut = PageFollow();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.SignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
    }

    [Fact]
    public async Task SignInToFollow_ForAPageThatOffersNoFollow_DoesNotChallengeAVisitorWhoIsSignedOut()
    {
        var pageId = Guid.NewGuid();
        var sut = PageFollow(signedIn: false);
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.SignInToFollow(pageId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public void TheFollowPageForm_IsAnonymous_ButItsPostValidatesAntiforgery()
    {
        var get = typeof(NotificationPageFollowController).GetMethod(nameof(NotificationPageFollowController.FollowPageForm));
        var post = typeof(NotificationPageFollowController).GetMethod(nameof(NotificationPageFollowController.RequestFollowPage));
        Assert.NotNull(get!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task FollowPageForm_SignedOut_FromAnOpenPage_OffersTheAddressForm()
    {
        AllowOpenPageFollow(askName: true);

        var result = await PageFollow(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None, name: true);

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

        var result = await PageFollow(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.AskName);
    }

    // Asking for names needs a widget on the published page that asks for them.
    [Fact]
    public async Task FollowPageForm_AskingForNames_OnAPageWhoseWidgetsDoNotAsk_ShowsNoNameFields()
    {
        AllowOpenPageFollow(askName: false);

        var result = await PageFollow(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None, name: true);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.AskName);
    }

    [Fact]
    public async Task FollowPageForm_SignedOut_ForAPageTheCheckRefuses_OffersSignInOnly()
    {
        var result = await PageFollow(signedIn: false).FollowPageForm(SourcePage, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        Assert.Null(model.PageTitle);
    }

    [Fact]
    public async Task FollowPageForm_SignedIn_GoesToTheSignedInFollowRoute()
    {
        var result = await PageFollow().FollowPageForm(SourcePage, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationPageFollowController.SignInToFollow), redirect.ActionName);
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

        var result = await PageFollow(signedIn: false).RequestFollowPage(
            SourcePage, "someone@example.test", "Sam", "Jones", CancellationToken.None, name: true);

        // A redirect, so a refresh asks for the page again instead of posting the form again.
        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal($"/notifications/pages/{SourcePage}/follow/check-your-email", redirect.Url);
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
        var result = await PageFollow(signedIn: false).RequestFollowPage(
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

        var result = await PageFollow(signedIn: false).RequestFollowPage(
            SourcePage, "bad", "1", null, CancellationToken.None);

        var model = Assert.IsType<FollowPageViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(outcome, model.Outcome);
        Assert.Equal("bad", model.Email);
        Assert.False(model.SignInOnly);
        Assert.Equal(outcome == OpenSignupOutcome.InvalidName, model.NameErrors.Count > 0);
    }

    [Fact]
    public async Task CheckYourEmailForPage_NamesThePage_AndSendsNothing()
    {
        AllowOpenPageFollow();

        var result = await PageFollow(signedIn: false).CheckYourEmailForPage(SourcePage, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/CheckYourEmail.cshtml", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.True(model.ForPage);
        Assert.Equal("KS4 guidance", model.ListName);
        Assert.Empty(_openSignup.ReceivedCalls());
    }

    [Fact]
    public async Task CheckYourEmailForPage_ForAPageNoLongerOpen_StillShowsThePage_WithoutAName()
    {
        var result = await PageFollow(signedIn: false).CheckYourEmailForPage(SourcePage, CancellationToken.None);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.ForPage);
        Assert.Null(model.ListName);
    }

    [Fact]
    public async Task RequestFollowPage_WhenTheSpamTrapIsFilled_LooksAccepted_ButCreatesAndSendsNothing()
    {
        AllowOpenPageFollow();

        var result = await PageFollow(signedIn: false).RequestFollowPage(
            SourcePage, "bot@example.test", null, null, CancellationToken.None, website: "http://spam.example");

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal($"/notifications/pages/{SourcePage}/follow/check-your-email", redirect.Url);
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

        await PageFollow(signedIn: false).RequestFollowPage(
            SourcePage, "someone@example.test", null, null, CancellationToken.None, website: null);

        await _openSignup.Received(1).RequestPageFollowAsync(
            "someone@example.test", Arg.Any<OpenPageFollowSource>(), Arg.Any<string>(),
            Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>());
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task FollowPage_SignedIn_ForAPublishedPageWithNoFollowWidget_FollowsNothing()
    {
        var pageId = Guid.NewGuid();
        var sut = PageFollow();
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
        var sut = PageFollow();
        _sourceCheck.OffersPageFollowAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);

        await sut.UnfollowPage(pageId, CancellationToken.None);

        await _subscriptions.Received(1).UnfollowPageAsync(UserSub, pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnfollowPage_ForAPageThatIsNotPublished_DoesNotRevealItsPath()
    {
        var pageId = Guid.NewGuid();
        var sut = PageFollow();
        _sourceCheck.IsPublishedPageAsync(pageId, Arg.Any<CancellationToken>()).Returns(false);
        _pageNodes.GetNodeByIdAsync(pageId).Returns(new PageNodeDto
        {
            Id = pageId, Segment = "draft", Path = "guidance/secret-draft", Title = "Draft", PageType = "content"
        });

        var result = await sut.UnfollowPage(pageId, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── Signed out: each action that needs a person asks them to sign in ─────

    [Fact]
    public async Task FollowPage_WhenSignedOut_Challenges_AndFollowsNothing()
    {
        var result = await PageFollow(signedIn: false).FollowPage(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().FollowPageAsync(default!, default, default);
        _welcome.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public async Task UnfollowPage_WhenSignedOut_Challenges_AndUnfollowsNothing()
    {
        var result = await PageFollow(signedIn: false).UnfollowPage(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().UnfollowPageAsync(default!, default, default);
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
        var sut = PageFollow(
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

        await PageFollow().FollowPage(pageId, CancellationToken.None);

        Assert.Null(seen!.FirstName);
        Assert.Null(seen.LastName);
    }
}
