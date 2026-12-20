using System.Reflection;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure.Notify;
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
    private readonly INotifyKeyVerifier _keyVerifier = Substitute.For<INotifyKeyVerifier>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly DfE.CheckPerformanceData.Application.Notifications.INotificationOutbox _outbox =
        Substitute.For<DfE.CheckPerformanceData.Application.Notifications.INotificationOutbox>();
    private readonly DfE.CheckPerformanceData.Application.Notifications.NotificationAbuseSettings _abuse = new();

    // A test that does not arrange the runtime state gets "no key anywhere". A test that arranges
    // one replaces this.
    public NotifySettingsControllerTests() =>
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

    private NotifySettingsController Sut(
        bool devToolsEnabled = false, string environmentName = "Development", string? impersonationEmailCookie = null)
    {
        _currentUser.UserId.Returns("admin-1");
        var httpContext = new DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())
        };
        if (impersonationEmailCookie is not null)
        {
            httpContext.Request.Headers.Cookie =
                $"{DevImpersonationConstants.EmailCookieName}={impersonationEmailCookie}";
        }

        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(environmentName);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SettingKeys.DevToolsEnabled] = devToolsEnabled ? "true" : "false"
            })
            .Build();

        var controller = new NotifySettingsController(
            _store, _runtime, _currentUser,
            _adminAccess,
            _keyVerifier, config, env, _settings, Options.Create(_abuse), _outbox)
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
        IReadOnlyList<string>? warnings = null, bool adminKeyUnreadable = false,
        bool configuredKeyFallback = false, NotifyApiKeyParts? configuredKey = null,
        OutboxBehaviour outbox = OutboxBehaviour.Hold) => new(
        Mode: mode, KeySource: keySource, KeyName: keyName, KeyLast4: keyLast4,
        TemplateId: templateId, TemplateIdSource: templateSource,
        ReplyToId: replyToId, ReplyToIdSource: replyToSource,
        SendingEnabled: mode != NotifyMode.SendingOff, ServiceLabel: serviceLabel,
        ConfiguredValueWarnings: warnings ?? [], DirectSends: DirectSendBehaviour.Mock, Outbox: outbox,
        AdminKeyUnreadable: adminKeyUnreadable, ConfiguredKeyFallback: configuredKeyFallback,
        ConfiguredKey: configuredKey);

    private static NotifyApiKeyParts ConfiguredParts() => new("env-key", Guid.NewGuid().ToString(), "beef");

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

    [Theory]
    [InlineData(true, "Development", true)]
    [InlineData(false, "Development", false)]
    [InlineData(true, "Production", false)]
    public async Task Index_OffersTheImpersonationEmail_OnlyWhereDevImpersonationExists(
        bool devToolsEnabled, string environmentName, bool expected)
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

        var result = await Sut(devToolsEnabled: devToolsEnabled, environmentName: environmentName).Index();

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(expected, model.ImpersonationEmailAvailable);
    }

    [Fact]
    public async Task Index_ShowsTheImpersonationEmailInUse()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

        var withReplacement = await Sut(devToolsEnabled: true, impersonationEmailCookie: "jo@example.org").Index();
        var without = await Sut(devToolsEnabled: true).Index();

        Assert.Equal("jo@example.org",
            Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(withReplacement).Model).ImpersonationEmail);
        Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmail,
            Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(without).Model).ImpersonationEmail);
    }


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
    public async Task Index_ShowsAKeyFromConfigurationOnly_AsSet()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, "env-key", "beef",
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.True(model.HasApiKey);
        Assert.False(model.HasStoredApiKey);
        Assert.Equal(ValueSource.Configuration, model.ApiKeySource);
        Assert.Equal("beef", model.ApiKeyLast4);
    }

    [Fact]
    public async Task Index_HasStoredApiKey_ComesFromTheStore_EvenWhenTheConfiguredKeyIsInUse()
    {
        // An unreadable stored key with a configured fallback: the configured key sends, and the
        // stored key must still be removable from the page.
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true, last4: "AB12"));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, "env-key", "beef", adminKeyUnreadable: true,
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.True(model.HasStoredApiKey);
    }

    [Fact]
    public async Task Index_NoKeyAnywhere_IsNotSet()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.False(model.HasApiKey);
        Assert.False(model.HasStoredApiKey);
    }

    // ── API key page: what is in use now, and what a saved key overrides ──

    [Fact]
    public async Task ApiKeyGet_WithOnlyAConfiguredKey_SaysSoAndHasNoStoredKey()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(version: 2, hasApiKey: false));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, "env-key", "beef",
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(await Sut().ApiKey()).Model);

        Assert.Equal(2, model.Version);
        Assert.False(model.HasExistingKey);
        Assert.Null(model.StoredKeyLast4);
        Assert.Equal("beef", model.ConfiguredKeyLast4);
    }

    [Fact]
    public async Task ApiKeyGet_WithAStoredAndAConfiguredKey_GivesTheLast4OfEach()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true, last4: "AB12"));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "AB12",
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(await Sut().ApiKey()).Model);

        Assert.True(model.HasExistingKey);
        Assert.Equal("AB12", model.StoredKeyLast4);
        Assert.Equal("beef", model.ConfiguredKeyLast4);
        Assert.False(model.StoredKeyUnreadable);
    }

    [Fact]
    public async Task ApiKeyGet_WithAnUnreadableStoredKey_SaysSo()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true, last4: "AB12"));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None, adminKeyUnreadable: true));

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(await Sut().ApiKey()).Model);

        Assert.True(model.StoredKeyUnreadable);
        Assert.Equal("AB12", model.StoredKeyLast4);
    }

    [Fact]
    public async Task ApiKeyGet_WithNoKeyAnywhere_HasNeitherLast4()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(await Sut().ApiKey()).Model);

        Assert.False(model.HasExistingKey);
        Assert.Null(model.StoredKeyLast4);
        Assert.Null(model.ConfiguredKeyLast4);
    }

    [Fact]
    public async Task ApiKeyPost_OnError_StillSaysWhichKeysExist()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true, last4: "AB12"));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "AB12",
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(await Sut().ApiKey(0, "")).Model);

        Assert.Equal("AB12", model.StoredKeyLast4);
        Assert.Equal("beef", model.ConfiguredKeyLast4);
    }

    [Fact]
    public async Task Index_CarriesAdminKeyUnreadable_FromTheRuntimeState()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.NoKey, ValueSource.None, adminKeyUnreadable: true));

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.True(model.AdminKeyUnreadable);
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

    // The settings summary shows the wait the purge really uses. A value saved below the life of
    // a confirm link is raised to that life, so the summary must show the raised value.
    [Fact]
    public async Task Index_ShowsASavedUnconfirmedWaitBelowTheMinimumAsTheMinimum()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(NotifyMode.Live, ValueSource.Admin));
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(2);

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.Equal(DfE.CheckPerformanceData.Application.Notifications.NotificationAbuseSettings.ConfirmationLifetimeDays, model.UnconfirmedDeleteDays);
    }

    // ── API key ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApiKeyPost_Blank_EnterAnApiKey()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));

        var result = await Sut().ApiKey(0, "");

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter an API key", model.ApiKeyError);
        await _store.DidNotReceiveWithAnyArgs().SetApiKeyAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task ApiKeyPost_Malformed_FormatError()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));

        var result = await Sut().ApiKey(0, "not-a-real-key");

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("correct format", model.ApiKeyError);
    }

    [Fact]
    public async Task ApiKeyPost_OnError_CarriesWhetherAKeyAlreadyExists()
    {
        // Otherwise the heading flips from "Replace" to "Add" the moment the form re-renders
        // with an error, even though a key is already stored.
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true));

        var blank = await Sut().ApiKey(0, "");
        var malformed = await Sut().ApiKey(0, "not-a-real-key");

        Assert.True(Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(blank).Model).HasExistingKey);
        Assert.True(Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(malformed).Model).HasExistingKey);
    }

    [Fact]
    public async Task ApiKeyPost_OnError_DoesNotRenderTheSubmittedValue()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));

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
        Assert.Contains($"ending in '{key[^4..]}'", body);
        Assert.DoesNotContain(key[..^4], body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApiKeyPost_ConcurrencyConflict_ReRendersWithMessage()
    {
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        _store.SetApiKeyAsync(key, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Conflict(5));
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: true));

        var result = await Sut().ApiKey(0, key);

        var model = Assert.IsType<NotifyApiKeyFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(5, model.Version);
        Assert.Contains("Somebody else changed", model.ApiKeyError);
        Assert.True(model.HasExistingKey);
    }

    [Fact]
    public async Task Remove_Get_ShowsFallbackSentence_WhenTheRuntimeHasAConfiguredFallback()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "CD34", configuredKeyFallback: true));
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(version: 1, hasApiKey: true));

        var result = await Sut().RemoveApiKey();

        var model = Assert.IsType<NotifyRemoveApiKeyViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.WillFallBackToConfiguration);
    }

    [Fact]
    public async Task Remove_Get_HidesFallbackSentence_WhenTheRuntimeHasNoConfiguredFallback()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "CD34", configuredKeyFallback: false));
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(version: 1, hasApiKey: true));

        var result = await Sut().RemoveApiKey();

        var model = Assert.IsType<NotifyRemoveApiKeyViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.WillFallBackToConfiguration);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovePost_PassesTheRuntimesFallbackAnswerToTheStore(bool fallback)
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, configuredKeyFallback: fallback));
        _store.RemoveApiKeyAsync(3, "admin-1", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(4));

        await Sut().RemoveApiKey(3);

        await _store.Received(1).RemoveApiKeyAsync(3, "admin-1", fallback, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remove_Get_ShowsTheStoredKeysOwnLast4_NotAConfiguredFallbacksLast4()
    {
        // A deployed environment can have both a configured key and an unreadable admin key: the
        // resolved state's KeyLast4 then names the configured fallback, not the stored row this
        // page is offering to remove — showing that value here would invite removing "the API key
        // ending CD34" when CD34 is not the row Remove actually deletes.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, keyLast4: "CD34", configuredKeyFallback: true));
        _store.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Snapshot(version: 1, hasApiKey: true, last4: "AB12"));

        var result = await Sut().RemoveApiKey();

        var model = Assert.IsType<NotifyRemoveApiKeyViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("AB12", model.Last4);
    }

    [Fact]
    public async Task Remove_Get_404_WhenNoAdminKeyIsStoredAtAll()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, null, null));
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot(hasApiKey: false));

        var result = await Sut().RemoveApiKey();

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Remove_Get_OffersRemoval_WhenTheStoredKeyIsUnreadable()
    {
        // KeySource resolves to Configuration (or None) when the stored admin key can't be
        // decrypted, but the row still holds one — an admin must be able to clear it without
        // ever being able to read it back.
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Configuration, null, null));
        _store.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Snapshot(version: 4, hasApiKey: true, last4: "EF56"));

        var result = await Sut().RemoveApiKey();

        var model = Assert.IsType<NotifyRemoveApiKeyViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("EF56", model.Last4);
        Assert.Equal(4, model.Version);
    }

    [Fact]
    public async Task RemovePost_ConcurrencyConflict_ReportsIt_AndDoesNotClaimSuccess()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());
        _store.RemoveApiKeyAsync(3, "admin-1", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Conflict(7));

        var sut = Sut();
        var result = await sut.RemoveApiKey(3);

        Assert.IsType<RedirectResult>(result);
        Assert.False(sut.TempData["NotifySettingsBannerIsSuccess"] is true);
        Assert.Contains("Somebody else changed", sut.TempData["NotifySettingsBannerBody"] as string);
    }

    [Fact]
    public async Task RemovePost_Success_SetsTheApiKeyRemovedBanner()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());
        _store.RemoveApiKeyAsync(3, "admin-1", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(4));

        var sut = Sut();
        var result = await sut.RemoveApiKey(3);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal("API key removed", sut.TempData["NotifySettingsBannerHeading"] as string);
        Assert.True(sut.TempData["NotifySettingsBannerIsSuccess"] is true);
    }

    [Fact]
    public async Task RemovePost_WithAConfiguredKey_SaysTheConfiguredKeyIsUsedAgain()
    {
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(NotifyMode.Live, ValueSource.Admin, "admin-key", "AB12",
                configuredKeyFallback: true, configuredKey: ConfiguredParts()));
        _store.RemoveApiKeyAsync(3, "admin-1", true, Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(4));

        var sut = Sut();
        await sut.RemoveApiKey(3);

        var body = sut.TempData["NotifySettingsBannerBody"] as string;
        Assert.NotNull(body);
        Assert.Contains("configuration", body);
        Assert.Contains("ending in 'beef'", body);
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
    public async Task IdsPost_ConcurrencyConflict_ReRendersWithMessage_AndKeepsTheTypedValues()
    {
        var templateId = Guid.NewGuid().ToString();
        var replyToId = Guid.NewGuid().ToString();
        _store.SetIdsAsync(templateId, replyToId, 2, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Conflict(9));

        var result = await Sut().Ids(2, templateId, replyToId);

        var model = Assert.IsType<NotifyIdsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(9, model.Version);
        Assert.Equal(templateId, model.GenericEmailTemplateId);
        Assert.Equal(replyToId, model.ReplyToId);
        Assert.Contains("Somebody else changed", model.GenericEmailTemplateIdError);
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
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State());

        var on = await Sut().Sending(0, true);
        var off = await Sut().Sending(1, false);

        Assert.IsType<RedirectResult>(on);
        Assert.IsType<RedirectResult>(off);
        await _store.Received(1).SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>());
        await _store.Received(1).SetSendingAsync(false, 1, "admin-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendingPost_On_WhileSimulating_SaysNobodyIsEmailed_NotThatEmailsAreHeld()
    {
        _store.SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(outbox: OutboxBehaviour.Simulate));

        var sut = Sut();
        await sut.Sending(0, true);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("nobody is emailed", body);
        Assert.DoesNotContain("held", body);
    }

    [Fact]
    public async Task SendingPost_On_WithNothingElseConfigured_SaysEmailsAreStillHeld()
    {
        // Turning the switch on does not by itself drain the outbox — a key, a template and a
        // usable link base all have to be in place too, and the message must not overpromise when
        // they are not.
        _store.SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(State(mode: NotifyMode.NoKey, keySource: ValueSource.None));

        var sut = Sut();
        await sut.Sending(0, true);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("Sending is on, but emails are still held", body);
        Assert.DoesNotContain("will now be sent", body);
    }

    [Fact]
    public async Task SendingPost_On_ReadyToDrain_SaysHeldEmailsWillNowBeSent()
    {
        _store.SetSendingAsync(true, 0, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Saved(1));
        _runtime.GetStateAsync(Arg.Any<CancellationToken>())
            .Returns(new NotifyRuntimeState(
                Mode: NotifyMode.Live, KeySource: ValueSource.Admin, KeyName: null, KeyLast4: null,
                TemplateId: "template", TemplateIdSource: ValueSource.Admin,
                ReplyToId: null, ReplyToIdSource: ValueSource.None,
                SendingEnabled: true, ServiceLabel: "Live service",
                ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));

        var sut = Sut();
        await sut.Sending(0, true);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("will now be sent", body);
    }

    [Fact]
    public async Task SendingPost_ConcurrencyConflict_ReRendersWithMessage_AndKeepsTheChoice()
    {
        _store.SetSendingAsync(true, 4, "admin-1", Arg.Any<CancellationToken>())
            .Returns(NotifySettingsSaveResult.Conflict(8));

        var result = await Sut().Sending(4, true);

        var model = Assert.IsType<NotifySendingFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(8, model.Version);
        Assert.True(model.SendingEnabled);
        Assert.Contains("Somebody else changed", model.Error);
    }

    [Fact]
    public async Task SendingPost_NoSelection_Error()
    {
        var result = await Sut().Sending(0, null);

        var model = Assert.IsType<NotifySendingFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Select whether the system should send emails", model.Error);
    }

    // Turning sending on sends every waiting email at once, so the form says how many wait.
    [Fact]
    public async Task SendingForm_SaysHowManyEmailsWait()
    {
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _outbox.CountWaitingAsync(Arg.Any<CancellationToken>()).Returns(12);

        var result = await Sut().Sending();

        var model = Assert.IsType<NotifySendingFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(12, model.WaitingEmails);
    }

    [Fact]
    public async Task SendingPost_NoSelection_StillSaysHowManyEmailsWait()
    {
        _outbox.CountWaitingAsync(Arg.Any<CancellationToken>()).Returns(3);

        var result = await Sut().Sending(0, null);

        var model = Assert.IsType<NotifySendingFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.WaitingEmails);
    }

    // ── Verify ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task VerifyPost_ValidatesAntiforgery()
    {
        var method = typeof(NotifySettingsController).GetMethod(nameof(NotifySettingsController.Verify));
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Theory]
    [InlineData(NotifyVerifyStatus.Works, "The API key works", true)]
    [InlineData(NotifyVerifyStatus.WorksNoTemplate, "The API key works", true)]
    [InlineData(NotifyVerifyStatus.KeyRejected, "GOV.UK Notify did not accept the API key", false)]
    [InlineData(NotifyVerifyStatus.TemplateNotFound, "GOV.UK Notify could not find the email template", false)]
    [InlineData(NotifyVerifyStatus.TemplateWrongShape, "The email template is not set up correctly", false)]
    [InlineData(NotifyVerifyStatus.Unreachable, "GOV.UK Notify could not be reached", false)]
    [InlineData(NotifyVerifyStatus.NoKey, "There is no API key to check", false)]
    public async Task VerifyPost_SetsTheBanner_ForEachOutcome(NotifyVerifyStatus status, string expectedHeading, bool expectedSuccess)
    {
        _keyVerifier.VerifyAsync("admin-1", Arg.Any<CancellationToken>())
            .Returns(new NotifyVerifyResult { Status = status });

        var sut = Sut();
        var result = await sut.Verify(CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal(expectedHeading, sut.TempData["NotifySettingsBannerHeading"]);
        Assert.Equal(expectedSuccess, sut.TempData["NotifySettingsBannerIsSuccess"]);
    }

    [Fact]
    public async Task VerifyPost_RateLimited_NamesTheConfiguredLimitAndTheResetTime()
    {
        _keyVerifier.VerifyAsync("admin-1", Arg.Any<CancellationToken>())
            .Returns(new NotifyVerifyResult
            {
                Status = NotifyVerifyStatus.RateLimited, LimitValue = 20, ResetsAtUtc = DateTime.UtcNow.AddMinutes(30)
            });

        var sut = Sut();
        await sut.Verify(CancellationToken.None);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("20 times", body);
        Assert.False((bool)sut.TempData["NotifySettingsBannerIsSuccess"]!);
    }

    [Fact]
    public async Task VerifyPost_RateLimitedWithNoResetTime_DoesNotInventOne()
    {
        _keyVerifier.VerifyAsync("admin-1", Arg.Any<CancellationToken>())
            .Returns(new NotifyVerifyResult { Status = NotifyVerifyStatus.RateLimited, LimitValue = 20 });

        var sut = Sut();
        await sut.Verify(CancellationToken.None);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("Try again later", body);
        Assert.DoesNotContain("UTC", body);
    }

    [Fact]
    public async Task VerifyKey_RateLimitedDuringBritishSummerTime_ShowsTheResetTimeInUtc()
    {
        // 12:30 UTC is 1:30pm in London in July. Admin pages show UTC.
        _keyVerifier.VerifyAsync("admin-1", Arg.Any<CancellationToken>())
            .Returns(new NotifyVerifyResult
            {
                Status = NotifyVerifyStatus.RateLimited, LimitValue = 20,
                ResetsAtUtc = new DateTime(2026, 7, 1, 12, 30, 0, DateTimeKind.Utc)
            });

        var sut = Sut();
        await sut.Verify(CancellationToken.None);

        var body = (string)sut.TempData["NotifySettingsBannerBody"]!;
        Assert.Contains("12:30pm UTC", body);
        Assert.DoesNotContain("1:30pm", body);
    }

    [Fact]
    public async Task VerifyPost_UsesTheCurrentUserId()
    {
        _keyVerifier.VerifyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new NotifyVerifyResult { Status = NotifyVerifyStatus.Works });

        await Sut().Verify(CancellationToken.None);

        await _keyVerifier.Received(1).VerifyAsync("admin-1", Arg.Any<CancellationToken>());
    }

    // ── Unconfirmed sign-ups ────────────────────────────────────────────────

    // What the form loaded with the stored values left at their defaults: off, and the minimum wait.
    private const string LoadedVersion = "False:7";

    [Fact]
    public async Task UnconfirmedSignupsGet_CarriesTheVersionOfTheStoredValues()
    {
        _settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns("True");
        _settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns("14");
        _settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns(true);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(14);

        var result = await Sut().UnconfirmedSignups();

        var model = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("True:14", model.Version);
    }

    [Fact]
    public async Task UnconfirmedSignupsPost_WhenTheValuesChangedSinceTheFormLoaded_ReportsItAndSavesNothing()
    {
        _settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns("True");
        _settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns("14");
        _settings.SaveManyIfUnchangedAsync(Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<IReadOnlyDictionary<string, string?>>())
            .Returns(false);
        _settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns(true);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(14);

        var result = await Sut().UnconfirmedSignups(LoadedVersion, null, "30");

        var model = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("Somebody else changed these settings", model.Error);
        Assert.Equal("True:14", model.Version);
        Assert.Equal("30", model.Days);
        Assert.False(model.DeleteEnabled);
        await _settings.DidNotReceiveWithAnyArgs().SaveManyAsync(default!);
    }

    [Fact]
    public async Task UnconfirmedSignupsPost_WithNoVersion_SavesNothing()
    {
        var result = await Sut().UnconfirmedSignups(null, "true", "30");

        Assert.Contains("Somebody else changed", Assert.IsType<NotifyUnconfirmedSignupsFormModel>(
            Assert.IsType<ViewResult>(result).Model).Error);
        await _settings.DidNotReceiveWithAnyArgs().SaveManyAsync(default!);
    }

    [Fact]
    public async Task UnconfirmedSignupsGet_ClampsASavedValueBelowTheMinimum()
    {
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(2);

        var result = await Sut().UnconfirmedSignups();

        var model = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("7", model.Days);
    }

    [Fact]
    public async Task UnconfirmedSignupsGet_ShowsTheStoredValues()
    {
        _settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns(false);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(14);

        var result = await Sut().UnconfirmedSignups();

        var model = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.DeleteEnabled);
        Assert.Equal("14", model.Days);
    }

    [Fact]
    public async Task UnconfirmedSignupsPost_SavesBothValuesTogether_AndReturnsToTheSettingsPage()
    {
        _settings.SaveManyIfUnchangedAsync(Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<IReadOnlyDictionary<string, string?>>())
            .Returns(true);
        var result = await Sut().UnconfirmedSignups(LoadedVersion, "true", " 30 ");

        Assert.Equal("/admin/notifications/settings", Assert.IsType<RedirectResult>(result).Url);
        await _settings.Received(1).SaveManyIfUnchangedAsync(
            Arg.Is<IReadOnlyDictionary<string, string?>>(e =>
                e[SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled] == "False"
                && e[SettingKeys.NotificationsUnconfirmedSignupPurgeDays] == "7"),
            Arg.Is<IReadOnlyDictionary<string, string?>>(d =>
            d.Count == 2
            && d[SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled] == "true"
            && d[SettingKeys.NotificationsUnconfirmedSignupPurgeDays] == "30"));
    }

    [Fact]
    public async Task UnconfirmedSignupsPost_UntickedBox_SavesOff()
    {
        _settings.SaveManyIfUnchangedAsync(Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<IReadOnlyDictionary<string, string?>>())
            .Returns(true);
        await Sut().UnconfirmedSignups(LoadedVersion, null, "7");

        await _settings.Received(1).SaveManyIfUnchangedAsync(
            Arg.Any<IReadOnlyDictionary<string, string?>>(),
            Arg.Is<IReadOnlyDictionary<string, string?>>(d =>
                d[SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled] == "false"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("6")]
    [InlineData("366")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task UnconfirmedSignupsPost_InvalidDays_ShowsTheErrorAndSavesNothing(string days)
    {
        var result = await Sut().UnconfirmedSignups(LoadedVersion, "true", days);

        var model = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotNull(model.DaysError);
        Assert.Equal(days, model.Days);
        await _settings.DidNotReceiveWithAnyArgs().SaveManyAsync(default!);
    }

    // The shortest wait follows the confirm link's configured life, not the default.
    [Fact]
    public async Task UnconfirmedSignups_WithALongerConfiguredLinkLife_UseItAsTheMinimum()
    {
        _abuse.ConfirmationLifetime = TimeSpan.FromDays(14);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(7);

        var shown = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(
            Assert.IsType<ViewResult>(await Sut().UnconfirmedSignups()).Model);
        var refused = Assert.IsType<NotifyUnconfirmedSignupsFormModel>(
            Assert.IsType<ViewResult>(await Sut().UnconfirmedSignups(shown.Version, "true", "10")).Model);

        Assert.Equal("14", shown.Days);
        Assert.Equal(14, shown.MinDays);
        Assert.Equal("The number of days must be between 14 and 365", refused.DaysError);
        Assert.Equal(14, refused.MinDays);
        await _settings.DidNotReceiveWithAnyArgs().SaveManyAsync(default!);
    }

    [Fact]
    public async Task Index_WithALongerConfiguredLinkLife_ShowsASavedWaitBelowItAsIt()
    {
        _abuse.ConfirmationLifetime = TimeSpan.FromDays(14);
        _store.GetAsync(Arg.Any<CancellationToken>()).Returns(Snapshot());
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(State(NotifyMode.Live, ValueSource.Admin));
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(7);

        var model = Assert.IsType<NotifySettingsIndexViewModel>(Assert.IsType<ViewResult>(await Sut().Index()).Model);

        Assert.Equal(14, model.UnconfirmedDeleteDays);
    }
    // Every settings page shows the key name and its last four characters, the Notify ids, or an
    // email address. A shared browser's cache must not keep any of them.
    [Fact]
    public void EveryGetAction_IsMarkedNoStore()
    {
        var unmarked = typeof(NotifySettingsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpGetAttribute>() is not null)
            .Where(m => m.GetCustomAttribute<DfE.CheckPerformanceData.Web.Extensions.RequiresNoStoreAttribute>() is null)
            .Select(m => m.Name)
            .ToList();

        Assert.Empty(unmarked);
    }

    public static TheoryData<string> GetActions() =>
        new(typeof(NotifySettingsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpGetAttribute>() is not null)
            .Select(m => m.Name));

    [Theory]
    [MemberData(nameof(GetActions))]
    public async Task EveryGetAction_SendsCacheControlNoStore(string action)
    {
        _store.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Snapshot(version: 3, hasApiKey: true, name: "live", last4: "abcd", templateId: "t-1", replyToId: "r-1"));
        var sut = Sut();
        var method = typeof(NotifySettingsController).GetMethods()
            .Single(m => m.Name == action && m.GetCustomAttribute<HttpGetAttribute>() is not null);

        var result = await (Task<IActionResult>)method.Invoke(sut, [])!;

        Assert.IsType<ViewResult>(result);
        Assert.Equal("no-store", sut.Response.Headers.CacheControl.ToString());
    }
}
