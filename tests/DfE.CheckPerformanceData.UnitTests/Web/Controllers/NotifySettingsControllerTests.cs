using System.Reflection;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.NotifySettings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class NotifySettingsControllerTests
{
    private readonly INotifyServiceSettingsStore _store = Substitute.For<INotifyServiceSettingsStore>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly DfE.CheckPerformanceData.Application.Admin.IAdminAccessPolicy _adminAccess =
        Substitute.For<DfE.CheckPerformanceData.Application.Admin.IAdminAccessPolicy>();

    private NotifySettingsController Sut(
        NotifySettings? configured = null, bool useFake = true)
    {
        _currentUser.UserId.Returns("admin-1");
        var httpContext = new DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())
        };
        var controller = new NotifySettingsController(
            _store, _runtime, _currentUser,
            Options.Create(configured ?? new NotifySettings()), new NotifyUseFakeSetting(useFake), _adminAccess)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static NotifyServiceSettingsSnapshot Snapshot(
        int version = 0, bool hasApiKey = false, string? name = null, string? last4 = null,
        bool sendingEnabled = false, string? templateId = null, string? replyToId = null) => new(
        Version: version, HasApiKey: hasApiKey, ApiKeyProtected: hasApiKey ? "protected" : null,
        ApiKeyName: name, ApiKeyLast4: last4, ApiKeySetAtUtc: null, ApiKeySetBy: null,
        GenericEmailTemplateId: templateId, ReplyToId: replyToId, SendingEnabled: sendingEnabled);

    private static NotifyRuntimeState State(
        NotifyMode mode = NotifyMode.NoKey, ValueSource keySource = ValueSource.None,
        string? keyName = null, string? keyLast4 = null, string? templateId = null,
        ValueSource templateSource = ValueSource.None, string? replyToId = null,
        ValueSource replyToSource = ValueSource.None, string serviceLabel = "No GOV.UK Notify service",
        IReadOnlyList<string>? warnings = null) => new(
        Mode: mode, KeySource: keySource, KeyName: keyName, KeyLast4: keyLast4,
        TemplateId: templateId, TemplateIdSource: templateSource,
        ReplyToId: replyToId, ReplyToIdSource: replyToSource,
        SendingEnabled: mode != NotifyMode.SendingOff, ServiceLabel: serviceLabel,
        ConfiguredValueWarnings: warnings ?? [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Hold);

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void ClassGate_IsNotificationSettings()
    {
        var gate = typeof(NotifySettingsController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSettings, gate!.SectionKey);
    }

    [Fact]
    public void EveryPost_ValidatesAntiforgery()
    {
        var postMethods = typeof(NotifySettingsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_ShowsSourceNameAndLast4_NeverTheKey()
    {
        _store.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Snapshot(version: 3, hasApiKey: true, name: "my-service", last4: "AB12", sendingEnabled: true));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "my-service", "AB12", serviceLabel: "Live"));

        var result = await Sut().Index();

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("my-service", model.ApiKeyName);
        Assert.Equal("AB12", model.ApiKeyLast4);
        Assert.Equal(ValueSource.Admin, model.ApiKeySource);
        Assert.Equal(3, model.Version);
        Assert.True(model.IsLive);
    }

    [Fact]
    public async Task Index_CanSendTestEmail_ReflectsTheGrant()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(NotifyMode.Live, ValueSource.Admin));
        _adminAccess.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationTestEmail)
            .Returns(true);

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.True(model.CanSendTestEmail);
    }

    [Fact]
    public async Task Index_CannotSendTestEmail_WhenNotGranted()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(NotifyMode.Live, ValueSource.Admin));
        _adminAccess.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationTestEmail)
            .Returns(false);

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.False(model.CanSendTestEmail);
    }

    // ── API key ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApiKeyPost_Blank_EnterAnApiKey()
    {
        var result = await Sut().ApiKey(0, "");

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter an API key", model.ApiKeyError);
        await _store.DidNotReceiveWithAnyArgs().SetApiKeyAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task ApiKeyPost_Malformed_FormatError()
    {
        var result = await Sut().ApiKey(0, "not-a-real-key");

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("correct format", model.ApiKeyError);
    }

    [Fact]
    public async Task ApiKeyPost_OnError_DoesNotRenderTheSubmittedValue()
    {
        var result = await Sut().ApiKey(0, "not-a-real-key");

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.ApiKey);
    }

    [Fact]
    public async Task ApiKeyPost_Valid_SavesAndRedirects_TempDataHasOnlyLast4()
    {
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        _store.SetApiKeyAsync(key, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));

        var sut = Sut();
        var result = await sut.ApiKey(0, key);

        Assert.IsType<RedirectResult>(result);
        var body = sut.TempData["NotifySettingsBannerBody"] as string;
        Assert.NotNull(body);
        Assert.Contains(key[^4..], body);
        Assert.DoesNotContain(key[..^4], body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApiKeyPost_ConcurrencyConflict_ReRendersWithMessage()
    {
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        _store.SetApiKeyAsync(key, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Conflict(5));

        var result = await Sut().ApiKey(0, key);

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(5, model.Version);
        Assert.Contains("Somebody else changed", model.ApiKeyError);
    }

    [Fact]
    public async Task Remove_Get_ShowsFallbackSentence_WhenConfigHasAKey()
    {
        var configuredKey = $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}";
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "CD34"));
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(version: 1, hasApiKey: true));

        var result = await Sut(new NotifySettings { ApiKey = configuredKey }, useFake: false).RemoveApiKey();

        var model = Assert.IsType<NotifyRemoveApiKeyViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.WillFallBackToConfiguration);
        Assert.Equal("CD34", model.Last4);
    }

    [Fact]
    public async Task Remove_Get_404_WhenKeySourceIsNotAdmin()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, null, null));

        var result = await Sut().RemoveApiKey();

        Assert.IsType<NotFoundResult>(result);
    }

    // ── IDs ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task IdsPost_NonGuid_FieldErrors()
    {
        var result = await Sut().Ids(0, "not-a-guid", "also-not-a-guid");

        var model = Assert.IsType<NotifyIdsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotNull(model.GenericEmailTemplateIdError);
        Assert.NotNull(model.ReplyToIdError);
    }

    [Fact]
    public async Task IdsPost_Blank_ClearsToConfiguration()
    {
        _store.SetIdsAsync(null, null, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));

        var result = await Sut().Ids(0, null, null);

        Assert.IsType<RedirectResult>(result);
        await _store.Received(1).SetIdsAsync(null, null, 0, "admin-1", Arg.Any<CancellationToken>());
    }

    // ── Sending ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendingPost_On_Off_Audited()
    {
        _store.SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));
        _store.SetSendingAsync(false, 1, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(2));

        var on = await Sut().Sending(0, true);
        var off = await Sut().Sending(1, false);

        Assert.IsType<RedirectResult>(on);
        Assert.IsType<RedirectResult>(off);
        await _store.Received(1).SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>());
        await _store.Received(1).SetSendingAsync(false, 1, "admin-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendingPost_NoSelection_Error()
    {
        var result = await Sut().Sending(0, null);

        var model = Assert.IsType<NotifySendingFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Select whether the system should send emails", model.Error);
    }
}
