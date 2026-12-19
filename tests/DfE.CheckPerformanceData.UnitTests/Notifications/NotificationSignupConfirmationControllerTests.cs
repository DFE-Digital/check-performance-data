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

// The controller for the sign-up confirmation pages. Its two standing rules: every action resolves the subscriber from the
// caller's OWN subject claim, never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationSignupConfirmationControllerTests : NotificationControllerTestBase
{
    // ── Confirming a mailing-list signup ────────────────────────────────────

    [Fact]
    public async Task ConfirmSignup_Get_NeverCallsConfirm_OnlyPreview()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));

        var result = await Confirmation(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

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

        var result = await Confirmation(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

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
        var sut = Confirmation(signedIn: false);

        var result = await sut.DoConfirmSignup("tok", "Florence", "Nightingale", CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/confirmed", redirect.Url);
        Assert.Equal("KS4 updates", sut.TempData["ConfirmedListName"]);
        Assert.Equal(true, sut.TempData["ConfirmedSuccess"]);
    }

    [Fact]
    public void SignupConfirmed_AfterASuccessfulConfirm_RendersTheConfirmedPage()
    {
        var sut = Confirmation(signedIn: false);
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
        var result = Confirmation(signedIn: false).SignupConfirmed();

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

        var result = await Confirmation(signedIn: false).DoConfirmSignup("tok", "<script>", null, CancellationToken.None);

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
        var sut = Confirmation(signedIn: false);

        var result = await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/confirmed", redirect.Url);
        Assert.Equal(false, sut.TempData["ConfirmedSuccess"]);
    }

    [Fact]
    public async Task ConfirmSignup_Get_ForAPageFollow_SaysItIsAboutThePage()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("", "KS4 guidance", NameCollection.None, null, null, SourcePage));

        var result = await Confirmation(signedIn: false).ConfirmSignup("tok", CancellationToken.None);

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
        var sut = Confirmation(signedIn: false);

        await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        Assert.Equal("KS4 guidance", sut.TempData["ConfirmedListName"]);
        Assert.Equal("/guidance/ks4", sut.TempData["ConfirmedPagePath"]);

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(sut.SignupConfirmed()).Model);
        Assert.True(model.Confirmed);
        Assert.True(model.ForPage);
        Assert.Equal("/guidance/ks4", model.PagePath);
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
        var sut = Confirmation(signedIn: false);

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
        var sut = Confirmation(signedIn: false);

        await sut.DoConfirmSignup("tok", null, null, CancellationToken.None);

        Assert.All(sut.TempData.Values, v => Assert.DoesNotContain("manage-tok", v?.ToString() ?? string.Empty));
    }

    [Theory]
    [InlineData("not-a-protected-value")]
    [InlineData("")]
    public void SignupConfirmed_WithAProtectedTokenThatCannotBeRead_ShowsNoPreferencesLink(string stored)
    {
        var sut = Confirmation(signedIn: false);
        sut.TempData["ConfirmedListName"] = "KS4 updates";
        sut.TempData["ConfirmedSuccess"] = true;
        sut.TempData["ConfirmedManageToken"] = stored;

        var model = Assert.IsType<JoinListViewModel>(Assert.IsType<ViewResult>(sut.SignupConfirmed()).Model);

        Assert.True(model.Confirmed);
        Assert.Null(model.ManagePath);
    }

    // The confirm page renders the live sign-up token in its form action and the typed names, so the
    // real response header must forbid storing it. These read the header the action itself writes.
    [Fact]
    public async Task ConfirmSignup_Get_SetsNoStoreOnTheResponse()
    {
        _openSignup.PreviewConfirmAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new ConfirmSignupPreview("ks4", "KS4 updates", NameCollection.Optional, "Zebedee", "Quennell"));
        var sut = Confirmation(signedIn: false);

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
        var sut = Confirmation(signedIn: false);

        await sut.DoConfirmSignup("tok", "<script>", null, CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }
}
