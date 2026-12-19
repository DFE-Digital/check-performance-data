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

// The controller for the signed-in preferences page. Its two standing rules: every action resolves the subscriber from the
// caller's OWN subject claim, never from the request, and every mutation redirects rather than rendering.
public sealed class NotificationPreferencesControllerTests : NotificationControllerTestBase
{
    // ── Own-subject scoping ─────────────────────────────────────────────────

    [Fact]
    public async Task Index_ReadsSubscriptionsForTheCallersOwnSubject()
    {
        _subscriptions.GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>())
            .Returns(new SubscriptionPreferences { Pages = [], Lists = [], HasAnySubscription = false });

        var result = await Preferences().Index(CancellationToken.None);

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

        var result = await Preferences().Index(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationPreferencesViewModel>(view.Model);
        Assert.True(model.Preferences.IsSuppressed);
        Assert.Equal(suppressedAt, model.Preferences.SuppressedAtUtc);
    }

    [Fact]
    public async Task Index_WhenNotSignedIn_Challenges()
    {
        var result = await Preferences(signedIn: false).Index(CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().GetPreferencesAsync(default!, default);
    }

    // ── Redirect behaviour ──────────────────────────────────────────────────


    // Every POST answers 303, so the browser fetches the target with GET whatever the method was.
    [Fact]
    public async Task StopAll_Redirects303ToTheNotificationsPage()
    {
        var result = await Preferences().StopAll(CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task LeaveList_RedirectsWith303_ToALocalReturnPath()
    {
        var result = await Preferences().LeaveList("a-list", "/guidance/ks4", CancellationToken.None);

        Assert.Equal("/guidance/ks4", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData(@"/\evil.example/")]
    public async Task LeaveList_RefusesAnOffsiteReturnPath_AndFallsBackWith303(string hostile)
    {
        var result = await Preferences().LeaveList("a-list", hostile, CancellationToken.None);

        Assert.Equal("/notifications", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── How often ───────────────────────────────────────────────────────────

    [Fact]
    public async Task SetCadence_RequiresSignIn()
    {
        var result = await Preferences(signedIn: false).SetCadence("Daily", CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().SetCadenceAsync(default!, default!, default);
    }

    [Fact]
    public async Task SetCadence_Redirects303WithABanner()
    {
        _subscriptions.SetCadenceAsync(UserSub, "Daily", Arg.Any<CancellationToken>()).Returns(true);
        var sut = Preferences();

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
        var sut = Preferences();

        await sut.SetCadence("Hourly", CancellationToken.None);

        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
    }

    [Fact]
    public async Task Index_PassesTheSendTimeText()
    {
        _subscriptions.GetPreferencesAsync(UserSub, Arg.Any<CancellationToken>())
            .Returns(new SubscriptionPreferences { Pages = [], Lists = [], HasAnySubscription = true });
        _sendTime.GetAsync().Returns(new DigestSendTimeText("at 8am", "on Mondays at 8am"));

        var result = await Preferences().Index(CancellationToken.None);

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

    // The signed-in preference pages list the address, the pages followed and the lists joined,
    // so a shared browser's cache must not keep them, the same as the token page.
    [Theory]
    [InlineData(nameof(NotificationPreferencesController.Index))]
    [InlineData(nameof(NotificationPreferencesController.ConfirmStopAll))]
    public void SignedInPreferencePages_AreNoStore(string action)
    {
        Assert.NotNull(typeof(NotificationPreferencesController).GetMethod(action)!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task LeaveList_WhenSignedOut_Challenges_AndLeavesNothing()
    {
        var result = await Preferences(signedIn: false).LeaveList("ks4", "/guidance", CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().LeaveListAsync(default!, default!, default);
    }

    [Fact]
    public async Task StopAll_WhenSignedOut_Challenges_AndStopsNothing()
    {
        var result = await Preferences(signedIn: false).StopAll(CancellationToken.None);

        Assert.IsType<ChallengeResult>(result);
        await _subscriptions.DidNotReceiveWithAnyArgs().UnsubscribeFromEverythingAsync(default!, default);
    }
}
