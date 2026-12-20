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

// The controller for joining a mailing list. Its two standing rules: every action resolves the subscriber from the
// caller's OWN subject claim, never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationListSignupControllerTests : NotificationControllerTestBase
{
    [Fact]
    public async Task JoinList_PassesTheSignedInUsersOrganisationSegments()
    {
        OfferTheListOnTheSourcePage();
        _currentUser.OrganisationUrn.Returns("100000");
        _currentUser.OrganisationLaestab.Returns("9334070");
        _currentUser.OrganisationTypeId.Returns("11");

        await ListSignup().JoinList("ks4", null, CancellationToken.None, SourcePage);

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

        await ListSignup().JoinList("ks4", null, CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Is<SubscriberIdentity>(i =>
                i.OrganisationUrn == null &&
                i.OrganisationLaestab == null &&
                i.OrganisationTypeId == null),
            "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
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
        var sut = ListSignup();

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
        var sut = ListSignup();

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
        var sut = ListSignup();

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
        var sut = ListSignup();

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
        var sut = ListSignup();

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
        var sut = ListSignup();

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

        await ListSignup().JoinList("ks4", null, CancellationToken.None);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task JoinList_WhenSignedOut_Challenges_AndJoinsNothing()
    {
        OfferTheListOnTheSourcePage();

        var result = await ListSignup(signedIn: false).JoinList("ks4", null, CancellationToken.None, SourcePage);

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

        var result = await ListSignup().JoinList("a-list", hostile, CancellationToken.None, SourcePage);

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
        var sut = ListSignup();

        var result = await sut.JoinList("a-list", null, CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.False(string.IsNullOrEmpty(sut.TempData["NotificationBanner"] as string));
    }

    [Fact]
    public async Task JoinList_WithNoReturnPath_AndAPageWithNoStoredPath_GoesToTheNotificationsPage()
    {
        OfferTheListOnTheSourcePage("a-list");
        _pageNodes.GetNodeByIdAsync(SourcePage).Returns((PageNodeDto?)null);

        var result = await ListSignup().JoinList("a-list", null, CancellationToken.None, SourcePage);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinList_HonoursALocalReturnPath()
    {
        OfferTheListOnTheSourcePage("a-list");

        var result = await ListSignup().JoinList("a-list", "/guidance/ks4", CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── Open mailing-list signup ────────────────────────────────────────────

    [Fact]
    public async Task RequestJoinList_ForAnAcceptedRequest_AlwaysRedirectsToTheSameCheckYourEmailPage()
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

        var result = await ListSignup(signedIn: false)
            .RequestJoinList("ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage);

        // A redirect, so a refresh asks for the page again instead of posting the form again. The
        // address is not in the URL.
        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/lists/ks4/check-your-email", redirect.Url);
    }

    [Fact]
    public async Task CheckYourEmailForList_ShowsThePage_AndSendsNothing()
    {
        var result = ListSignup(signedIn: false).CheckYourEmailForList("ks4");

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("~/Views/Notifications/CheckYourEmail.cshtml", view.ViewName);
        Assert.False(Assert.IsType<JoinListViewModel>(view.Model).ForPage);
        Assert.Empty(_openSignup.ReceivedCalls());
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

        await ListSignup(signedIn: false).RequestJoinList(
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

        await ListSignup().JoinList("ks4", null, CancellationToken.None, SourcePage);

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

        await ListSignup().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _subscriptions.Received(1).JoinListAsync(
            Arg.Any<SubscriberIdentity>(), "ks4", Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(),
            SourcePage);
    }

    [Fact]
    public async Task JoinListPage_BackFromSignIn_GoesBackToThePageThatOffersTheList()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/ks4");
        var value = _joinIntents.Issue(_session, "ks4");

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_GoesBackToThePageThatOffersTheList()
    {
        ActiveNamesList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/ks4");

        var result = await ListSignup().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_WithNoSourcePage_GoesToThePreferencesPage()
    {
        ActiveNamesList();
        _sourceCheck.OffersListAsync(null, "ks4", Arg.Any<CancellationToken>()).Returns(true);

        var result = await ListSignup().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task JoinListWithNames_FromAPageThatIsNotPublished_GoesToThePreferencesPage()
    {
        ActiveNamesList();
        OfferTheListOnTheSourcePage();
        PublishTheSourcePageAt("guidance/draft");
        var sut = ListSignup();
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
        var sut = ListSignup();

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

        await ListSignup(signedIn: false).RequestJoinList(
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
            var sut = ListSignup(signedIn: false);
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

        var result = await ListSignup(signedIn: false).RequestJoinList(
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
        var sut = ListSignup(signedIn: false);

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

        var result = await ListSignup(signedIn: false).RequestJoinList("ks4", "nope", cancellationToken: CancellationToken.None, from: SourcePage);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("JoinList", view.ViewName);
        var model = Assert.IsType<JoinListViewModel>(view.Model);
        Assert.Equal(outcome, model.Outcome);
        // The re-rendered form posts again, so it has to keep the page it came from.
        Assert.Equal(SourcePage, model.From);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_FromAPageTheCheckRefuses_OffersSignInOnly()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.SignInOnly);
        await _sourceCheck.Received(1).AllowsOpenListSignupAsync(SourcePage, "ks4", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JoinListPage_SignedOut_FromAnAllowedPage_OffersTheForm_AndKeepsTheSource()
    {
        ActiveList();
        AllowOpenSignupFromTheSourcePage();

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.SignInOnly);
        Assert.Equal(SourcePage, model.From);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_FromAPageTheCheckRefuses_SendsNothing_AndOffersSignInOnly()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();

        var result = await ListSignup(signedIn: false).RequestJoinList(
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

        await ListSignup(signedIn: false).RequestJoinList(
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

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None);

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
        var sut = ListSignup();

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
        var sut = ListSignup();

        await sut.JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        Assert.NotNull(typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.JoinListPage))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task JoinListPage_SignedIn_WithAWrongValue_ShowsTheJoinThisListPage_AndJoinsNothing()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        _joinIntents.Issue(_session, "ks4");

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: "forged");

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ConfirmJoin);
    }

    [Fact]
    public async Task JoinListPage_SignedIn_BackFromTheSignInThisPageStarted_JoinsOnce()
    {
        ActiveList();
        OfferTheListOnTheSourcePage();
        var value = _joinIntents.Issue(_session, "ks4");
        var sut = ListSignup();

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
        var sut = ListSignup();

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

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: value);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).NotOffered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinListPage_SignedIn_WithoutAPageThatOffersTheList_SaysItIsNotAvailable(bool withSource)
    {
        ActiveList();

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, withSource ? SourcePage : null);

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

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, SourcePage);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationPreferencesController.Index), redirect.ActionName);
        // The preferences page is on another controller, so the redirect must name it.
        Assert.Equal(NotificationPreferencesController.Name, redirect.ControllerName);
        Assert.Equal(nameof(NotificationPreferencesController), redirect.ControllerName + "Controller");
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

        await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_ForAClosedList_WritesNothingToTheSession()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = false
        });

        await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        Assert.Empty(_session.Keys);
    }

    // A ticked widget sends "signIn" so the visitor sees the sign-in page, even when the same page
    // also has an unticked widget for the list.
    [Fact]
    public async Task JoinListPage_SignedOut_AskedForTheSignInPage_OffersSignInOnly_EvenFromAnOpenPage()
    {
        ActiveList();
        AllowOpenSignupFromTheSourcePage();

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage, signIn: true);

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

        var result = await ListSignup(signedIn: false).StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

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

        var result = await ListSignup().StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

        Assert.StartsWith($"/notifications/lists/ks4/join?from={SourcePage}&intent=", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task StartSignInToJoinList_ForAClosedOrMissingList_IssuesNothing_AndShowsTheJoinPage()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);

        var result = await ListSignup(signedIn: false).StartSignInToJoinList("ks4", null, CancellationToken.None);

        Assert.Equal("/notifications/lists/ks4/join", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public void StartSignInToJoinList_IsAnAntiforgeryPost()
    {
        var method = typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.StartSignInToJoinList))!;

        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void SignInToJoinList_Get_SetsNoStoreOnTheRedirect()
    {
        var sut = ListSignup(signedIn: false);

        sut.SignInToJoinList("ks4", SourcePage);

        Assert.Single(sut.Response.Headers.CacheControl);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    // The GET route is kept for old links. It never issues a value and never asks the identity
    // provider: it shows the join page.
    [Fact]
    public void SignInToJoinList_Get_OnlyShowsTheJoinPage()
    {
        var result = ListSignup(signedIn: false).SignInToJoinList("ks4 list", SourcePage);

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

        var result = await ListSignup().JoinListPage("ks4", CancellationToken.None, SourcePage, intent: "forged");

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ConfirmJoin);
    }

    [Fact]
    public void TheJoinThisListPage_IsAGet_AndTheJoinIsAPostWithAntiforgery()
    {
        var page = typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.JoinListPage))!;
        Assert.NotNull(page.GetCustomAttribute<HttpGetAttribute>());
        var join = typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.JoinList))!;
        Assert.NotNull(join.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(join.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        var names = typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.JoinListWithNames))!;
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

        var result = await ListSignup().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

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

        var result = await ListSignup().JoinListWithNames("ks4", null, null, CancellationToken.None, SourcePage);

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

        var result = await ListSignup().JoinListWithNames("ks4", "Zebedee", "Quennell", CancellationToken.None, SourcePage);

        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default);
        Assert.True(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).NotOffered);
    }

    [Fact]
    public async Task JoinListPage_ForAnUnknownList_OffersNoForm()
    {
        _reader.GetListByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListDto?)null);

        var result = await ListSignup(signedIn: false).JoinListPage("nope", CancellationToken.None);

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

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None);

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

        var result = await ListSignup(signedIn: false).RequestJoinList("ks4", "someone@example.test", cancellationToken: CancellationToken.None);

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
        var post = typeof(NotificationListSignupController).GetMethod(nameof(NotificationListSignupController.RequestJoinList));
        Assert.NotNull(post);
        Assert.NotNull(post!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task RequestJoinList_WhenTheSpamTrapIsFilled_LooksAccepted_ButCreatesAndSendsNothing()
    {
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });
        AllowOpenSignupFromTheSourcePage();

        var result = await ListSignup(signedIn: false).RequestJoinList(
            "ks4", "bot@example.test", cancellationToken: CancellationToken.None, from: SourcePage,
            website: "http://spam.example");

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/lists/ks4/check-your-email", redirect.Url);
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

        var result = await ListSignup(signedIn: false).RequestJoinList(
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

        await ListSignup(signedIn: false).RequestJoinList(
            "ks4", "someone@example.test", cancellationToken: CancellationToken.None, from: SourcePage, website: "");

        await _openSignup.Received(1).RequestAsync(
            "someone@example.test", "ks4", Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        Assert.Empty(_logger.Entries);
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

        var result = await ListSignup().RequestJoinList(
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

        var result = await ListSignup().RequestJoinList(
            "ks4", "anyone@elsewhere.test", cancellationToken: CancellationToken.None, from: SourcePage, website: "x");

        Assert.IsType<SeeOtherRedirectResult>(result);
        await _openSignup.DidNotReceiveWithAnyArgs().RequestAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task RequestJoinList_SignedOut_ForAListThePageDoesNotOffer_SendsNothing_AndDoesNotNameTheList()
    {
        ActiveList();

        var result = await ListSignup(signedIn: false).RequestJoinList(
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

        var result = await ListSignup(signedIn: false).RequestJoinList(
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

        var result = await ListSignup(signedIn: false).RequestJoinList(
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

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, withSource ? SourcePage : null);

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

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("KS4 updates", model.ListName);
        Assert.True(model.SignInOnly);
    }

    [Fact]
    public async Task JoinListPage_SignedOut_AskedForTheSignInPage_ForAListThePageDoesNotOffer_DoesNotNameTheList()
    {
        ActiveList();

        var result = await ListSignup(signedIn: false).JoinListPage("ks4", CancellationToken.None, SourcePage, signIn: true);

        Assert.Null(Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(result).Model).ListName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartSignInToJoinList_ForAListThePageDoesNotOffer_IssuesNothing_AndStartsNoSignIn(bool signedIn)
    {
        ActiveList();

        var result = await ListSignup(signedIn).StartSignInToJoinList("ks4", SourcePage, CancellationToken.None);

        Assert.Equal($"/notifications/lists/ks4/join?from={SourcePage}", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task JoinListWithNames_WhenSignedOut_Challenges_AndJoinsNothing()
    {
        var result = await ListSignup(signedIn: false).JoinListWithNames("ks4", "Ada", "Lovelace", CancellationToken.None, SourcePage);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().JoinListAsync(default!, default!, default, default, default);
    }
}
