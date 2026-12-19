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

// The controller for the pages that email links open. Its two standing rules: every action resolves the subscriber from the
// caller's OWN subject claim, never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationLinksControllerTests : NotificationControllerTestBase
{
    // ── One-click unsubscribe (RFC 8058) ────────────────────────────────────

    [Fact]
    public void TheOneClickUnsubscribePost_IsAnonymousAndSkipsAntiforgery()
    {
        // Required by RFC 8058, not an oversight: a mail provider firing List-Unsubscribe holds no
        // session and cannot carry an antiforgery token. Demanding either would make the button fail
        // silently in Gmail and Outlook. A regression here would be invisible until senders complained.
        var method = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.Unsubscribe));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(method.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>());
        Assert.Null(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void ThePreviewLinkPage_IsAnonymous_AndNeedsNoToken()
    {
        var method = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.PreviewLink));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.Empty(method.GetParameters());
    }

    [Fact]
    public void ThePreviewLinkPage_RendersItsView_AndAsksSearchEnginesToStayAway()
    {
        var sut = Links(signedIn: false);

        var result = sut.PreviewLink();

        Assert.IsType<ViewResult>(result);
        Assert.Contains("noindex", sut.Response.Headers["X-Robots-Tag"].ToString());
    }

    [Fact]
    public void TheUnsubscribeConfirmationGet_IsAnonymous()
    {
        var method = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.ConfirmUnsubscribe));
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

        await Links(signedIn: false).ConfirmUnsubscribe("tok", CancellationToken.None);

        await _tokens.DidNotReceiveWithAnyArgs().RedeemAsync(default!, default);
    }

    [Fact]
    public async Task Unsubscribe_WithAValidToken_Returns200()
    {
        // A non-2xx tells a mail provider the unsubscribe failed. It may keep showing the button or
        // flag the sender.
        _tokens.RedeemAsync("tok", Arg.Any<CancellationToken>()).Returns(true);

        var result = await Links(signedIn: false).Unsubscribe("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.True(Assert.IsType<UnsubscribedViewModel>(view.Model).Succeeded);
        Assert.Null(view.StatusCode);
    }

    [Fact]
    public async Task TokenSetCadence_ValidToken_SavesAndGoesBackToThePreferencesPage()
    {
        _tokenPreferences.SetCadenceAsync("tok", "Weekly", Arg.Any<CancellationToken>()).Returns(true);
        var sut = Links(signedIn: false);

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
        var sut = Links(signedIn: false);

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
        var method = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.SetCadenceFromPreferences))!;
        var landing = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.TokenPreferences))!;

        Assert.NotNull(method.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(landing.GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task Unsubscribe_WithAnUnknownToken_Returns404_WithTheSamePage()
    {
        // The page is still the service's own page, so a person who posts the form sees what to do.
        // The status tells a mail client that the link is not valid, so it does not retry.
        _tokens.RedeemAsync("tok", Arg.Any<CancellationToken>()).Returns(false);

        var result = await Links(signedIn: false).Unsubscribe("tok", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.False(Assert.IsType<UnsubscribedViewModel>(view.Model).Succeeded);
        Assert.Equal(StatusCodes.Status404NotFound, view.StatusCode);
    }

    [Fact]
    public void TheOneClickUnsubscribePost_TakesOnlyTheTokenFromTheRoute()
    {
        // A mail client sends an empty body or "List-Unsubscribe=One-Click". The action must not
        // need anything from the body, a cookie or a session.
        var method = typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.Unsubscribe))!;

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

        var result = await Links(signedIn: false).ConfirmUnsubscribe("nonsense", CancellationToken.None);

        var model = Assert.IsType<UnsubscribeViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Target);
    }

    [Fact]
    public async Task ConfirmUnsubscribe_ForAUsedToken_RendersTheSameGenericPageAsAnUnknownOne()
    {
        // A used link must look like an unknown one, or the page tells a visitor which tokens were real.
        _tokens.DescribeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new UnsubscribeTarget { Scope = SubscriberTokenScope.UnsubscribeAll, Description = "Exclusions", AlreadyUnsubscribed = true });

        var result = await Links(signedIn: false).ConfirmUnsubscribe("used", CancellationToken.None);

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

        var result = await Links(signedIn: false).ConfirmUnsubscribe("good", CancellationToken.None);

        Assert.NotNull(Assert.IsType<UnsubscribeViewModel>(Assert.IsType<ViewResult>(result).Model).Target);
        await _tokens.DidNotReceive().RedeemAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ── Preferences by link, for a subscriber with no DfE Sign-in account ───

    [Fact]
    public void ThePreferencesByLinkEndpoints_AreAnonymous_AndNotCached()
    {
        foreach (var name in new[]
                 {
                     nameof(NotificationLinksController.TokenPreferences),
                     nameof(NotificationLinksController.StopPageFromPreferences),
                     nameof(NotificationLinksController.LeaveListFromPreferences)
                 })
        {
            var method = typeof(NotificationLinksController).GetMethod(name);
            Assert.NotNull(method!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
        }

        Assert.NotNull(typeof(NotificationLinksController).GetMethod(nameof(NotificationLinksController.TokenPreferences))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task TokenPreferences_ForAValidLink_ShowsWhatTheHolderGets()
    {
        var pageId = Guid.NewGuid();
        _tokenPreferences.GetAsync("tok", Arg.Any<CancellationToken>())
            .Returns(new TokenPreferences([new TokenPreferencesPage(pageId, "KS4 guidance", "guidance/ks4")], []));

        var result = await Links(signedIn: false).TokenPreferences("tok", CancellationToken.None);

        var model = Assert.IsType<TokenPreferencesViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("tok", model.Token);
        Assert.Equal(pageId, Assert.Single(model.Preferences!.Pages).Id);
    }

    [Fact]
    public async Task TokenPreferences_ForAnUnknownLink_ShowsTheNoLongerValidPage()
    {
        var result = await Links(signedIn: false).TokenPreferences("tok", CancellationToken.None);

        var model = Assert.IsType<TokenPreferencesViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Preferences);
    }

    [Fact]
    public async Task StopPageFromPreferences_StopsThePage_AndGoesBackToThePreferences()
    {
        var pageId = Guid.NewGuid();
        _tokenPreferences.StopPageAsync("tok", pageId, Arg.Any<CancellationToken>()).Returns(true);
        var sut = Links(signedIn: false);

        var result = await sut.StopPageFromPreferences("tok", pageId, CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/notifications/preferences/tok", redirect.Url);
        Assert.Equal("You will no longer get emails about this page.", sut.TempData["NotificationBanner"]);
        await _tokenPreferences.Received(1).StopPageAsync("tok", pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeaveListFromPreferences_ForAnUnknownLink_SaysNothingWasChanged()
    {
        var sut = Links(signedIn: false);

        var result = await sut.LeaveListFromPreferences("tok", Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Null(sut.TempData["NotificationBanner"]);
    }

    // ── Leaving a list from the preferences link ────────────────────────────

    [Fact]
    public async Task LeaveListFromPreferences_ForAKnownLink_LeavesThatList_AndSaysSo()
    {
        var listId = Guid.NewGuid();
        _tokenPreferences.LeaveListAsync("tok", listId, Arg.Any<CancellationToken>()).Returns(true);
        var sut = Links(signedIn: false);

        var result = await sut.LeaveListFromPreferences("tok", listId, CancellationToken.None);

        Assert.Equal("/notifications/preferences/tok", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Equal("You have left the mailing list.", sut.TempData["NotificationBanner"]);
        await _tokenPreferences.Received(1).LeaveListAsync("tok", listId, Arg.Any<CancellationToken>());
    }
}
