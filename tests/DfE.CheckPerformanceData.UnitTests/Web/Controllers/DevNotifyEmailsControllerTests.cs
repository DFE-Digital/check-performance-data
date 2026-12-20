using System.Reflection;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

// The endpoint that gives a test the emails the console fake "sent" to an address. It returns live
// links, so it exists only with dev tools on, never in Production, only while the capture is on,
// and only for an administrator with the notification settings section.
public sealed class DevNotifyEmailsControllerTests
{
    private readonly IDevNotifyCapture _capture = Substitute.For<IDevNotifyCapture>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();

    private static NotifyRuntimeState State(ValueSource keySource) => new(
        Mode: NotifyMode.NoKey, KeySource: keySource, KeyName: null, KeyLast4: null,
        TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
        SendingEnabled: true, ServiceLabel: "Test", ConfiguredValueWarnings: [],
        DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Simulate, LinkBaseValid: true,
        AdminKeyUnreadable: false);

    private DevNotifyEmailsController Sut(
        bool devTools = true, string environment = "Development", bool captureOn = true,
        ValueSource keySource = ValueSource.None)
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(keySource));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SettingKeys.DevToolsEnabled] = devTools ? "true" : "false"
            })
            .Build();
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environment);
        _capture.IsEnabled.Returns(captureOn);

        return new DevNotifyEmailsController(config, env, _capture, _runtime)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static DevCapturedEmail Email(string body) => new(
        new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc), "template-1", "ref-1",
        new Dictionary<string, string?> { ["body"] = body }, "https://host/notifications/unsubscribe/abc");

    [Theory]
    [InlineData(false, "Development", true)]
    [InlineData(true, "Production", true)]
    [InlineData(true, "Development", false)]
    public async Task Emails_IsNotFound_UnlessDevToolsAreOnOutsideProductionWithTheCaptureOn(
        bool devTools, string environment, bool captureOn)
    {
        var result = await Sut(devTools, environment, captureOn).Emails("e2e@example.test", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _capture.DidNotReceiveWithAnyArgs().ReadAsync(default!, default);
    }

    // A key typed in the admin area makes the host able to send for real. The endpoint then
    // refuses, so a test that reads it first stops before it turns sending on.
    [Theory]
    [InlineData(ValueSource.Admin)]
    [InlineData(ValueSource.Configuration)]
    public async Task Emails_IsNotFound_WhileARealKeyIsInUse(ValueSource keySource)
    {
        var result = await Sut(keySource: keySource).Emails("e2e@example.test", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _capture.DidNotReceiveWithAnyArgs().ReadAsync(default!, default);
    }

    [Fact]
    public async Task Emails_ReturnsTheCapturedEmailsForTheAddress()
    {
        _capture.ReadAsync("e2e@example.test", Arg.Any<CancellationToken>()).Returns([Email("newest"), Email("older")]);

        var result = await Sut().Emails("e2e@example.test", CancellationToken.None);

        var json = Assert.IsType<JsonResult>(result);
        var emails = Assert.IsAssignableFrom<IReadOnlyList<DevCapturedEmail>>(json.Value);
        Assert.Equal(["newest", "older"], emails.Select(e => e.Personalisation["body"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Emails_WithNoAddress_IsABadRequest(string? address)
    {
        var result = await Sut().Emails(address, CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        await _capture.DidNotReceiveWithAnyArgs().ReadAsync(default!, default);
    }

    [Fact]
    public async Task Emails_IsNeverStoredInACache()
    {
        var sut = Sut();
        _capture.ReadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        await sut.Emails("e2e@example.test", CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        Assert.NotNull(typeof(DevNotifyEmailsController).GetMethod(nameof(DevNotifyEmailsController.Emails))!
            .GetCustomAttribute<RequiresNoStoreAttribute>());
    }

    [Fact]
    public void TheController_IsGatedToTheNotificationSettingsSection()
    {
        var gate = typeof(DevNotifyEmailsController).GetCustomAttribute<RequireAdminSectionAttribute>();

        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSettings, gate!.SectionKey);
    }

    [Fact]
    public void Emails_IsAGetAtTheRouteTheE2ETestsUse()
    {
        var get = typeof(DevNotifyEmailsController).GetMethod(nameof(DevNotifyEmailsController.Emails))!
            .GetCustomAttribute<HttpMethodAttribute>();

        Assert.IsType<HttpGetAttribute>(get);
        Assert.Equal("dev/notify/emails", get!.Template);
    }
}
