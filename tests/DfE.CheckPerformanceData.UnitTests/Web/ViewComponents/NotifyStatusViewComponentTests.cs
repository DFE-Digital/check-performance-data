using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using DfE.CheckPerformanceData.Web.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.ViewComponents;

// Banner mode has to name every applicable reason at once — for example both "no key" and
// "sending off" — not only the single resolved Mode, because the resolver's precedence order
// picks one winner even when several conditions are simultaneously true.
public sealed class NotifyStatusViewComponentTests
{
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly IAdminAccessPolicy _adminAccess = Substitute.For<IAdminAccessPolicy>();

    private NotifyStatusViewComponent Sut()
    {
        var component = new NotifyStatusViewComponent(_runtime, _adminAccess);
        component.ViewComponentContext = new ViewComponentContext
        {
            ViewContext = new Microsoft.AspNetCore.Mvc.Rendering.ViewContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };
        return component;
    }

    private static NotifyStatusViewModel ModelOf(IViewComponentResult result)
    {
        var view = Assert.IsType<ViewViewComponentResult>(result);
        return Assert.IsType<NotifyStatusViewModel>(view.ViewData!.Model);
    }

    private static string ViewNameOf(IViewComponentResult result) =>
        Assert.IsType<ViewViewComponentResult>(result).ViewName!;

    private static NotifyRuntimeState State(
        NotifyMode mode, ValueSource keySource, ValueSource templateSource = ValueSource.Admin,
        bool sendingEnabled = true, string serviceLabel = "my-service", bool linkBaseValid = true,
        bool adminKeyUnreadable = false) => new(
        Mode: mode, KeySource: keySource, KeyName: null, KeyLast4: null,
        TemplateId: null, TemplateIdSource: templateSource,
        ReplyToId: null, ReplyToIdSource: ValueSource.None,
        SendingEnabled: sendingEnabled, ServiceLabel: serviceLabel,
        ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Hold,
        LinkBaseValid: linkBaseValid, AdminKeyUnreadable: adminKeyUnreadable);

    // ── ServiceLine ────────────────────────────────────────────────────────

    [Fact]
    public async Task ServiceLine_RendersTheServiceLineView_WithLabelAndLiveFlag()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, sendingEnabled: true, serviceLabel: "Live service"));

        var result = await Sut().InvokeAsync(NotifyStatusDisplay.ServiceLine);

        Assert.Equal("ServiceLine", ViewNameOf(result));
        var model = ModelOf(result);
        Assert.Equal("Live service", model.ServiceLabel);
        Assert.True(model.IsLive);
    }

    [Fact]
    public async Task ServiceLine_DoesNotCallAdminAccess()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None));

        await Sut().InvokeAsync(NotifyStatusDisplay.ServiceLine);

        await _adminAccess.DidNotReceiveWithAnyArgs().CanAccessAsync(default!, default!);
    }

    // ── Banner: Live ──────────────────────────────────────────────────────

    [Fact]
    public async Task Banner_Live_RendersTheBannerView_WithNoReasons()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin));

        var result = await Sut().InvokeAsync(NotifyStatusDisplay.Banner);

        Assert.Equal("Banner", ViewNameOf(result));
        var model = ModelOf(result);
        Assert.True(model.IsLive);
        Assert.Empty(model.Reasons);
    }

    // ── Banner: single reasons ────────────────────────────────────────────

    [Fact]
    public async Task Banner_NoKey_ReportsNoKeyOnly()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.NoKey], model.Reasons);
    }

    [Fact]
    public async Task Banner_KeyUnreadable_ReportsKeyUnreadableOnly()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.KeyUnreadable, ValueSource.None, adminKeyUnreadable: true));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.KeyUnreadable], model.Reasons);
    }

    [Fact]
    public async Task Banner_SendingOffWithAnUnreadableKeyAndNoFallback_ReportsBothReasons()
    {
        // Sending off and an unreadable key with no configured fallback are simultaneously true —
        // the banner must still name the key problem as KeyUnreadable rather than the more generic
        // NoKey, even though SendingOff is the Mode that actually won resolution.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.SendingOff, ValueSource.None, sendingEnabled: false, adminKeyUnreadable: true));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.SendingOff, NotifyMockReason.KeyUnreadable], model.Reasons);
    }

    [Fact]
    public async Task Banner_NoTemplate_ReportsNoTemplateOnly_WhenKeyIsPresent()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoTemplate, ValueSource.Admin, templateSource: ValueSource.None));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.NoTemplate], model.Reasons);
    }

    [Fact]
    public async Task Banner_NoLinkBase_ReportsNoLinkBaseOnly()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(
                NotifyMode.NoLinkBase, ValueSource.Admin, templateSource: ValueSource.Admin,
                linkBaseValid: false));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.NoLinkBase], model.Reasons);
    }

    [Fact]
    public async Task Banner_SendingOff_WithKeyAndTemplatePresent_ReportsSendingOffOnly()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.SendingOff, ValueSource.Admin, sendingEnabled: false));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.SendingOff], model.Reasons);
    }

    // ── Banner: multiple simultaneous reasons ────────────────────────────

    [Fact]
    public async Task Banner_SendingOffAndNoKey_ReportsBoth()
    {
        // The precedence-resolved Mode is SendingOff (it wins over NoKey), but the banner must
        // still name the missing key too.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.SendingOff, ValueSource.None, sendingEnabled: false));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.SendingOff, NotifyMockReason.NoKey], model.Reasons);
    }

    [Fact]
    public async Task Banner_SendingOffAndNoLinkBase_ReportsBoth()
    {
        // NoLinkBase is only the resolved Mode when nothing else is wrong; here SendingOff wins,
        // but a broken link base still needs fixing, so the banner names both.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.SendingOff, ValueSource.Admin, sendingEnabled: false, linkBaseValid: false));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.SendingOff, NotifyMockReason.NoLinkBase], model.Reasons);
    }

    [Fact]
    public async Task Banner_NoKeyAndNoTemplate_ReportsBoth()
    {
        // The missing key and the missing template are independent facts about the state, so an
        // admin who fixes the key sees the template warning immediately rather than on a
        // follow-up page load.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None, templateSource: ValueSource.None));

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.Equal([NotifyMockReason.NoKey, NotifyMockReason.NoTemplate], model.Reasons);
    }

    // ── Banner: the "…" change link gate ─────────────────────────────────

    [Fact]
    public async Task Banner_NotLive_AsksAdminAccessForNotificationSettings_AndCarriesTheAnswer()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None));
        _adminAccess.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationSettings)
            .Returns(true);

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.True(model.CanManageSettings);
        await _adminAccess.Received(1).CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationSettings);
    }

    [Fact]
    public async Task Banner_NotLive_AdminAccessDenied_CarriesFalse()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None));
        _adminAccess.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationSettings)
            .Returns(false);

        var model = ModelOf(await Sut().InvokeAsync(NotifyStatusDisplay.Banner));

        Assert.False(model.CanManageSettings);
    }

    [Fact]
    public async Task Banner_Live_DoesNotCallAdminAccess()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin));

        await Sut().InvokeAsync(NotifyStatusDisplay.Banner);

        await _adminAccess.DidNotReceiveWithAnyArgs().CanAccessAsync(default!, default!);
    }
}
