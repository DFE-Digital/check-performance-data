using System.Reflection;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

// The endpoint that runs a summary gather now for one cadence, so an end-to-end test does not wait
// for the schedule. It exists only with dev tools on, never in Production, and only for an
// administrator with the notification settings section.
public sealed class DevNotifyDigestControllerTests
{
    private readonly IDevDigestRunner _runner = Substitute.For<IDevDigestRunner>();

    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();

    private readonly IDevNotifyCapture _capture = Substitute.For<IDevNotifyCapture>();

    private static NotifyRuntimeState State(ValueSource keySource) => new(
        Mode: NotifyMode.NoKey, KeySource: keySource, KeyName: null, KeyLast4: null,
        TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
        SendingEnabled: true, ServiceLabel: "Test", ConfiguredValueWarnings: [],
        DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Simulate, LinkBaseValid: true,
        AdminKeyUnreadable: false);

    private DevNotifyDigestController Sut(
        bool? devTools = true, string environment = "Development", ValueSource keySource = ValueSource.None,
        bool captureOn = true)
    {
        _capture.IsEnabled.Returns(captureOn);
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(keySource));
        var values = new Dictionary<string, string?>();
        if (devTools.HasValue) values[SettingKeys.DevToolsEnabled] = devTools.Value ? "true" : "false";
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environment);

        return new DevNotifyDigestController(config, env, _runner, _capture, _runtime)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Theory]
    [InlineData(false, "Development")]
    [InlineData(null, "Development")]
    [InlineData(true, "Production")]
    [InlineData(false, "Production")]
    public async Task Run_IsNotFound_UnlessDevToolsAreOnOutsideProduction(bool? devTools, string environment)
    {
        var result = await Sut(devTools, environment).Run(DigestCadence.Daily, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _runner.DidNotReceiveWithAnyArgs().RunNowAsync(default!, default);
    }

    // The same gate as the capture endpoint: a host that is not set up for the fake refuses too.
    [Fact]
    public async Task Run_IsNotFound_WhenTheCaptureIsOff()
    {
        var result = await Sut(captureOn: false).Run(DigestCadence.Daily, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _runner.DidNotReceiveWithAnyArgs().RunNowAsync(default!, default);
    }

    // With a real key and sending on, a forced gather would queue a second summary to real
    // subscribers for a period already sent.
    [Theory]
    [InlineData(ValueSource.Configuration)]
    [InlineData(ValueSource.Admin)]
    public async Task Run_IsNotFound_WhenARealNotifyKeyIsInUse(ValueSource keySource)
    {
        var result = await Sut(keySource: keySource).Run(DigestCadence.Daily, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _runner.DidNotReceiveWithAnyArgs().RunNowAsync(default!, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Immediate")]
    [InlineData("daily")]
    [InlineData("Monthly")]
    public async Task Run_WithACadenceThatIsNotASummary_IsABadRequest(string? cadence)
    {
        var result = await Sut().Run(cadence, CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        await _runner.DidNotReceiveWithAnyArgs().RunNowAsync(default!, default);
    }

    [Theory]
    [InlineData(DigestCadence.Daily)]
    [InlineData(DigestCadence.Weekly)]
    public async Task Run_RunsTheGatherForTheCadence_AndReturnsWhatItDid(string cadence)
    {
        var sendId = Guid.NewGuid();
        _runner.RunNowAsync(cadence, Arg.Any<CancellationToken>())
            .Returns(new DigestGatherResult(cadence, DigestGatherStatus.Queued, sendId, Recipients: 2, Items: 3));

        var result = await Sut().Run(cadence, CancellationToken.None);

        var json = Assert.IsType<JsonResult>(result);
        var body = Assert.IsType<DevNotifyDigestController.RunResponse>(json.Value);
        Assert.Equal(new DevNotifyDigestController.RunResponse(cadence, "Queued", sendId, 2, 3), body);
        await _runner.Received(1).RunNowAsync(cadence, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TheController_IsGatedToTheNotificationSettingsSection()
    {
        var gate = typeof(DevNotifyDigestController).GetCustomAttribute<RequireAdminSectionAttribute>();

        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSettings, gate!.SectionKey);
    }

    [Fact]
    public void Run_IsAPostUnderDev()
    {
        var post = typeof(DevNotifyDigestController).GetMethod(nameof(DevNotifyDigestController.Run))!
            .GetCustomAttribute<HttpMethodAttribute>();

        Assert.IsType<HttpPostAttribute>(post);
        Assert.StartsWith("dev/", post!.Template);
    }

    // A link on another site must not make a signed-in admin's browser start a summary early.
    [Fact]
    public void Run_ValidatesTheAntiforgeryToken()
    {
        var check = typeof(DevNotifyDigestController).GetMethod(nameof(DevNotifyDigestController.Run))!
            .GetCustomAttribute<ValidateAntiForgeryTokenAttribute>();

        Assert.NotNull(check);
    }

    // The response names the send that a run queued, so a shared cache must not keep it.
    [Fact]
    public async Task Run_SetsNoStoreOnTheResponse_AndIsMarkedForIt()
    {
        _runner.RunNowAsync(DigestCadence.Daily, Arg.Any<CancellationToken>())
            .Returns(new DigestGatherResult(DigestCadence.Daily, DigestGatherStatus.Queued, Guid.NewGuid(), Recipients: 2, Items: 3));
        var sut = Sut();

        await sut.Run(DigestCadence.Daily, CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        Assert.NotNull(typeof(DevNotifyDigestController).GetMethod(nameof(DevNotifyDigestController.Run))!
            .GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>());
    }
}
