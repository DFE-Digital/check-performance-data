using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Authentication;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.NotifySettings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class DevImpersonationEmailControllerTests
{
    private const string SyntheticSubject = "00000000-0000-0000-0000-000000000001";

    private readonly ISubscriberReconciler _reconciler = Substitute.For<ISubscriberReconciler>();

    private DevImpersonationEmailController Sut(
        string environmentName = "Development",
        bool devToolsEnabled = true,
        string? cookieEmail = null,
        string authenticationType = DevImpersonationConstants.Scheme,
        string? roleCookie = null,
        ILogger<DevImpersonationEmailController>? logger = null)
    {
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environmentName);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SettingKeys.DevToolsEnabled] = devToolsEnabled ? "true" : "false"
            })
            .Build();

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, SyntheticSubject),
                new Claim(ClaimTypes.Email, cookieEmail ?? DevImpersonationTicketBuilder.SyntheticEmail),
                new Claim(ClaimTypes.Name, "Dev impersonation user"),
                new Claim("organisation_name", "Kingsmead School")
            ], authenticationType))
        };
        var cookies = new List<string>();
        if (roleCookie is not null) cookies.Add($"{DevImpersonationConstants.CookieName}={roleCookie}");
        if (cookieEmail is not null) cookies.Add($"{DevImpersonationConstants.EmailCookieName}={cookieEmail}");
        if (cookies.Count > 0) http.Request.Headers.Cookie = string.Join("; ", cookies);

        var controller = new DevImpersonationEmailController(
            config, env, _reconciler, logger ?? NullLogger<DevImpersonationEmailController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static string? SetCookieHeader(Controller controller) =>
        controller.Response.Headers.SetCookie.FirstOrDefault(h =>
            h != null && h.StartsWith(DevImpersonationConstants.EmailCookieName + "=", StringComparison.Ordinal));

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void ClassGate_IsNotificationSettings()
    {
        var gate = typeof(DevImpersonationEmailController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSettings, gate!.SectionKey);
    }

    [Fact]
    public void EveryPost_ValidatesAntiforgery()
    {
        var postMethods = typeof(DevImpersonationEmailController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    [Theory]
    [InlineData("Development", false)]
    [InlineData("Production", true)]
    public async Task EveryAction_IsNotFound_WhereDevImpersonationDoesNotExist(string environmentName, bool devToolsEnabled)
    {
        Assert.IsType<NotFoundResult>(Sut(environmentName, devToolsEnabled).Index());
        Assert.IsType<NotFoundResult>(await Sut(environmentName, devToolsEnabled).Save("jo@example.org", CancellationToken.None));
        Assert.IsType<NotFoundResult>(await Sut(environmentName, devToolsEnabled).Remove(CancellationToken.None));
        await _reconciler.DidNotReceiveWithAnyArgs().ReconcileAsync(default!, default);
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public void Index_PrefillsTheCurrentReplacementAddress()
    {
        var result = Sut(cookieEmail: "jo@example.org").Index();

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DevImpersonationEmailViewModel>(view.Model);
        Assert.Equal("jo@example.org", model.Email);
    }

    // ── Save ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    public async Task Save_AnUnusableAddress_RedisplaysTheFormWithAnError(string? email)
    {
        var sut = Sut();

        var result = await sut.Save(email, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Index", view.ViewName);
        var model = Assert.IsType<DevImpersonationEmailViewModel>(view.Model);
        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
        Assert.Null(SetCookieHeader(sut));
        await _reconciler.DidNotReceiveWithAnyArgs().ReconcileAsync(default!, default);
    }

    [Fact]
    public async Task Save_WritesTheNormalisedAddressToTheCookie_AndReturnsToEmailSettings()
    {
        var sut = Sut();

        var result = await sut.Save("  Jo.Tester@Example.org ", CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/settings", redirect.Url);
        var cookie = SetCookieHeader(sut);
        Assert.NotNull(cookie);
        Assert.Contains("jo.tester%40example.org", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(true, sut.TempData["NotifySettingsBannerIsSuccess"]);
    }

    [Fact]
    public async Task Save_WhenTheMoveClaimsAnAnonymousRow_LeavesTheOneTimeNoticeForTheNextPage()
    {
        _reconciler.ReconcileAsync(Arg.Any<SubscriberIdentity>(), Arg.Any<CancellationToken>())
            .Returns(ReconcileOutcome.Claimed);
        var controller = Sut();

        await controller.Save("jo@example.org", CancellationToken.None);

        Assert.Equal(
            "jo@example.org",
            controller.TempData[DfE.CheckPerformanceData.Infrastructure.Authentication.SubscriberClaimNotice.TempDataKey]);
    }

    [Fact]
    public async Task Save_WhenTheMoveClaimsNothing_LeavesNoNotice()
    {
        _reconciler.ReconcileAsync(Arg.Any<SubscriberIdentity>(), Arg.Any<CancellationToken>())
            .Returns(ReconcileOutcome.Refreshed);
        var controller = Sut();

        await controller.Save("jo@example.org", CancellationToken.None);

        Assert.False(controller.TempData.ContainsKey(
            DfE.CheckPerformanceData.Infrastructure.Authentication.SubscriberClaimNotice.TempDataKey));
    }

    [Fact]
    public async Task Save_MovesTheImpersonatedSubscriberOntoTheNewAddress()
    {
        // Sign-in is what normally moves a subscriber's stored address, and an impersonated
        // session never signs in, so without this the emails for pages already followed would
        // keep going to the synthetic address.
        await Sut().Save("jo@example.org", CancellationToken.None);

        await _reconciler.Received(1).ReconcileAsync(
            Arg.Is<SubscriberIdentity>(i => i.UserSub == SyntheticSubject && i.Email == "jo@example.org"
                && i.OrganisationName == "Kingsmead School"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_InARealSignInSession_DoesNotTouchThatPersonsSubscriberRow()
    {
        // A real DfE Sign-in session keeps its own address; the replacement only ever applies to
        // the synthetic impersonation user.
        await Sut(authenticationType: "Cookies").Save("jo@example.org", CancellationToken.None);

        await _reconciler.DidNotReceiveWithAnyArgs().ReconcileAsync(default!, default);
    }

    [Fact]
    public async Task Save_StillSucceeds_WhenMovingTheSubscriberFails()
    {
        _reconciler.ReconcileAsync(Arg.Any<SubscriberIdentity>(), Arg.Any<CancellationToken>())
            .Returns<Task<ReconcileOutcome>>(_ => throw new InvalidOperationException("database down"));
        var sut = Sut();

        var result = await sut.Save("jo@example.org", CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.NotNull(SetCookieHeader(sut));
    }

    [Fact]
    public async Task Save_WhenMovingTheSubscriberFailsWithTheAddress_LogsNoExceptionAndNoAddress()
    {
        const string address = "jo@example.org";
        _reconciler.ReconcileAsync(Arg.Any<SubscriberIdentity>(), Arg.Any<CancellationToken>())
            .Returns<Task<ReconcileOutcome>>(_ => throw new InvalidOperationException($"no row for {address}"));
        var logger = new CapturingLogger();

        await Sut(logger: logger).Save(address, CancellationToken.None);

        var entry = Assert.Single(logger.Entries);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(address, entry.Message);
        Assert.Contains(nameof(InvalidOperationException), entry.Message);
    }

    private sealed class CapturingLogger : ILogger<DevImpersonationEmailController>
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((formatter(state, exception), exception));
    }

    // ── Remove ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Remove_ExpiresTheCookie_AndMovesTheSubscriberBackToTheSyntheticAddress()
    {
        var sut = Sut(cookieEmail: "jo@example.org");

        var result = await sut.Remove(CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/settings", redirect.Url);
        var cookie = SetCookieHeader(sut);
        Assert.NotNull(cookie);
        Assert.Contains("expires=Thu, 01 Jan 1970", cookie, StringComparison.OrdinalIgnoreCase);
        await _reconciler.Received(1).ReconcileAsync(
            Arg.Is<SubscriberIdentity>(i => i.Email == DevImpersonationTicketBuilder.SyntheticEmail),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_MovesTheSubscriberBackToTheAddressOfTheRoleBeingImpersonated()
    {
        var sut = Sut(cookieEmail: "jo@example.org", roleCookie: DevImpersonationConstants.AdminValue);

        await sut.Remove(CancellationToken.None);

        await _reconciler.Received(1).ReconcileAsync(
            Arg.Is<SubscriberIdentity>(i => i.Email == "dev-impersonation-admin@dev.test"),
            Arg.Any<CancellationToken>());
    }

    // The form shows the address a developer typed, so neither render may be stored.
    [Fact]
    public void Index_SetsNoStoreOnTheResponse()
    {
        var sut = Sut(cookieEmail: "jo@example.org");

        sut.Index();

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Remove_SetsNoStoreOnTheResponse_AndIsMarkedForIt()
    {
        var sut = Sut(cookieEmail: "jo@example.org");

        await sut.Remove(CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        Assert.NotNull(typeof(DevImpersonationEmailController).GetMethod(nameof(DevImpersonationEmailController.Remove))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }

    [Fact]
    public async Task Save_AnUnusableAddress_SetsNoStoreOnTheReRender()
    {
        var sut = Sut();

        await sut.Save("not-an-email", CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }
}
