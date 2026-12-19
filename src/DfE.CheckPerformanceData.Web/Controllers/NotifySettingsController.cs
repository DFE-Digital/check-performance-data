using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Authentication;
using DfE.CheckPerformanceData.Web.Models.NotifySettings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The admin area for GOV.UK Notify configuration: the API key, the two Notify ids, and whether
// the system sends email at all. Every POST here carries the row's version and reports a
// concurrency conflict rather than silently overwriting another admin's more recent save.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class NotifySettingsController(
    INotifyServiceSettingsStore settingsStore,
    INotifyRuntime notifyRuntime,
    ICurrentUserService currentUser,
    IAdminAccessPolicy adminAccess,
    INotifyKeyVerifier keyVerifier,
    IConfiguration configuration,
    IHostEnvironment environment,
    ISettingService settings,
    IOptions<NotificationAbuseSettings> abuse,
    INotificationOutbox outbox) : Controller
{
    // The life of a confirm link sets the shortest wait before an unconfirmed sign-up is deleted.
    private TimeSpan ConfirmationLifetime => abuse.Value.ConfirmationLifetime;

    // Internal so the impersonation email page, which returns here, reports through the same banner.
    internal const string BannerHeadingKey = "NotifySettingsBannerHeading";
    internal const string BannerBodyKey = "NotifySettingsBannerBody";
    internal const string BannerIsSuccessKey = "NotifySettingsBannerIsSuccess";
    private const string ConcurrencyMessage =
        "Somebody else changed these settings while you were editing. Check the values and try again.";

    [HttpGet("/admin/notifications/settings")]
    [RequiresNoStore]
    public async Task<IActionResult> Index()
    {
        // The page shows an email address, so it must not stay in a shared cache.
        Response.NoStore();

        var snapshot = await settingsStore.GetAsync();
        var state = await notifyRuntime.GetStateAsync();
        var canSendTestEmail = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationTestEmail);
        var impersonationEmailAvailable = DevImpersonationAvailability.IsEnabled(configuration, environment);

        return View(new NotifySettingsIndexViewModel
        {
            ServiceLabel = state.ServiceLabel,
            IsLive = state.IsLive,
            SendingEnabled = snapshot.SendingEnabled,
            UnconfirmedDeleteEnabled = await settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled),
            UnconfirmedDeleteDays = UnconfirmedSignupPurgeRules.ClampDays(
                await settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays), ConfirmationLifetime),
            Version = snapshot.Version,
            // Set when either key is in use or a key is saved here: a key from configuration alone
            // still sends, so the page must not call it "Not set".
            HasApiKey = snapshot.HasApiKey || state.KeySource != ValueSource.None,
            HasStoredApiKey = snapshot.HasApiKey,
            ApiKeyName = state.KeyName,
            ApiKeyLast4 = state.KeyLast4,
            ApiKeySource = state.KeySource,
            TemplateId = state.TemplateId,
            TemplateIdSource = state.TemplateIdSource,
            ReplyToId = state.ReplyToId,
            ReplyToIdSource = state.ReplyToIdSource,
            ConfiguredValueWarnings = state.ConfiguredValueWarnings,
            AdminKeyUnreadable = state.AdminKeyUnreadable,
            CanSendTestEmail = canSendTestEmail,
            ImpersonationEmailAvailable = impersonationEmailAvailable,
            ImpersonationEmail = impersonationEmailAvailable
                ? DevImpersonationEmailController.ReadReplacement(Request) ?? DevImpersonationEmailController.DefaultEmailFor(Request)
                : null,
            BannerHeading = TempData[BannerHeadingKey] as string,
            BannerBody = TempData[BannerBodyKey] as string,
            BannerIsSuccess = TempData[BannerIsSuccessKey] is true
        });
    }

    [HttpGet("/admin/notifications/settings/api-key")]
    [RequiresNoStore]
    public async Task<IActionResult> ApiKey()
    {
        // The page shows the key's name and last four characters.
        Response.NoStore();
        return View(await ApiKeyFormAsync(version: null, error: null));
    }

    [HttpPost("/admin/notifications/settings/api-key")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> ApiKey(int version, string? apiKey)
    {
        // A refused save shows the settings form again.
        Response.NoStore();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            // The submitted value is never re-rendered, even on error — see the form model, which
            // has no value carried back from this POST.
            return View(await ApiKeyFormAsync(version, "Enter an API key"));
        }

        if (!NotifyApiKeyFormat.IsValid(apiKey))
        {
            return View(await ApiKeyFormAsync(version,
                "Enter the API key in the correct format. Copy the whole key that " +
                "GOV.UK Notify showed you when you created it."));
        }

        var result = await settingsStore.SetApiKeyAsync(apiKey, version, currentUser.UserId ?? "unknown");
        if (result.ConcurrencyConflict)
        {
            return View(await ApiKeyFormAsync(result.NewVersion, ConcurrencyMessage));
        }

        var last4 = apiKey.Trim()[^4..];
        TempData[BannerHeadingKey] = "API key saved";
        TempData[BannerBodyKey] = $"Emails will use the key ending in '{last4}'.";
        TempData[BannerIsSuccessKey] = true;
        return Redirect("/admin/notifications/settings");
    }

    [HttpGet("/admin/notifications/settings/api-key/remove")]
    [RequiresNoStore]
    public async Task<IActionResult> RemoveApiKey()
    {
        // The page shows the stored key's last four characters.
        Response.NoStore();

        // Gated on whether a key is stored, not on whether it currently resolves through Admin —
        // an unreadable stored key still needs to be removable, and its last 4 characters are
        // plain metadata on the row rather than anything that needs decrypting.
        var snapshot = await settingsStore.GetAsync();
        if (!snapshot.HasApiKey) return NotFound();

        var fallsBack = (await notifyRuntime.GetStateAsync()).ConfiguredKeyFallback;
        return View(new NotifyRemoveApiKeyViewModel
        {
            Version = snapshot.Version,
            // The stored row's own last 4, not the resolved state's — a configured fallback key can
            // be what state.KeyLast4 actually names when the stored one is unreadable, and this page
            // is specifically about removing the stored row, never the configured key.
            Last4 = snapshot.ApiKeyLast4 ?? "????",
            WillFallBackToConfiguration = fallsBack
        });
    }

    [HttpPost("/admin/notifications/settings/api-key/remove")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> RemoveApiKey(int version)
    {
        Response.NoStore();

        var state = await notifyRuntime.GetStateAsync();
        var fallsBack = state.ConfiguredKeyFallback;
        var result = await settingsStore.RemoveApiKeyAsync(version, currentUser.UserId ?? "unknown", fallsBack);
        if (result.ConcurrencyConflict)
        {
            TempData[BannerHeadingKey] = "Could not remove the API key";
            TempData[BannerBodyKey] = ConcurrencyMessage;
            TempData[BannerIsSuccessKey] = false;
            return Redirect("/admin/notifications/settings");
        }

        TempData[BannerHeadingKey] = "API key removed";
        if (state.ConfiguredKey is { } configured)
        {
            TempData[BannerBodyKey] =
                $"Emails will use the key from this environment's configuration, ending in '{configured.Last4}'.";
        }
        TempData[BannerIsSuccessKey] = true;
        return Redirect("/admin/notifications/settings");
    }

    // The API key form, with the key saved here and the configured key, so the page can say which
    // key is in use and what a saved key overrides. Only names and last 4 characters, never a key.
    // A null version takes the stored row's version (the first GET); an error re-render keeps the
    // version the form posted, or the new one after a conflict.
    private async Task<NotifyApiKeyFormModel> ApiKeyFormAsync(int? version, string? error)
    {
        var snapshot = await settingsStore.GetAsync();
        var state = await notifyRuntime.GetStateAsync();
        return new NotifyApiKeyFormModel
        {
            Version = version ?? snapshot.Version,
            ApiKeyError = error,
            HasExistingKey = snapshot.HasApiKey,
            StoredKeyLast4 = snapshot.HasApiKey ? snapshot.ApiKeyLast4 ?? "????" : null,
            ConfiguredKeyLast4 = state.ConfiguredKey?.Last4,
            StoredKeyUnreadable = state.AdminKeyUnreadable
        };
    }

    // Turning the switch on is not by itself enough to make the outbox actually drain — a key, a
    // template and a usable link base all have to be in place too. Read fresh, after the switch's
    // own write, so this reflects what just changed rather than whatever this request resolved
    // before it.
    private async Task<string> SendingOnMessageAsync()
    {
        var state = await notifyRuntime.GetStateAsync();
        return state.Outbox == OutboxBehaviour.Send
            ? "Page-change emails that were waiting will now be sent. Stop any you no longer want from the send history."
            : "Sending is on, but emails are still held because the service is not fully configured yet.";
    }

    [HttpGet("/admin/notifications/settings/ids")]
    [RequiresNoStore]
    public async Task<IActionResult> Ids()
    {
        // The page shows the Notify template id and reply-to id.
        Response.NoStore();

        var snapshot = await settingsStore.GetAsync();
        return View(new NotifyIdsFormModel
        {
            Version = snapshot.Version,
            GenericEmailTemplateId = snapshot.GenericEmailTemplateId,
            ReplyToId = snapshot.ReplyToId
        });
    }

    [HttpPost("/admin/notifications/settings/ids")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Ids(int version, string? genericEmailTemplateId, string? replyToId)
    {
        // A refused save shows the settings form again.
        Response.NoStore();

        string? templateError = null;
        string? replyToError = null;

        if (!string.IsNullOrWhiteSpace(genericEmailTemplateId) && !Guid.TryParse(genericEmailTemplateId, out _))
        {
            templateError = "Enter the email template ID in the correct format, like " +
                "3fa85f64-5717-4562-b3fc-2c963f66afa6";
        }

        if (!string.IsNullOrWhiteSpace(replyToId) && !Guid.TryParse(replyToId, out _))
        {
            replyToError = "Enter the reply-to email ID in the correct format, like " +
                "3fa85f64-5717-4562-b3fc-2c963f66afa6";
        }

        if (templateError is not null || replyToError is not null)
        {
            return View(new NotifyIdsFormModel
            {
                Version = version,
                GenericEmailTemplateId = genericEmailTemplateId,
                GenericEmailTemplateIdError = templateError,
                ReplyToId = replyToId,
                ReplyToIdError = replyToError
            });
        }

        var result = await settingsStore.SetIdsAsync(
            genericEmailTemplateId, replyToId, version, currentUser.UserId ?? "unknown");
        if (result.ConcurrencyConflict)
        {
            return View(new NotifyIdsFormModel
            {
                Version = result.NewVersion,
                GenericEmailTemplateId = genericEmailTemplateId,
                ReplyToId = replyToId,
                GenericEmailTemplateIdError = ConcurrencyMessage
            });
        }

        TempData[BannerHeadingKey] = "IDs saved";
        TempData[BannerIsSuccessKey] = true;
        return Redirect("/admin/notifications/settings");
    }

    [HttpGet("/admin/notifications/settings/sending")]
    [RequiresNoStore]
    public async Task<IActionResult> Sending()
    {
        // Every settings page is no-store, so no page of this area stays in a shared cache.
        Response.NoStore();

        var snapshot = await settingsStore.GetAsync();
        return View(new NotifySendingFormModel
        {
            Version = snapshot.Version, SendingEnabled = snapshot.SendingEnabled,
            WaitingEmails = await outbox.CountWaitingAsync()
        });
    }

    [HttpPost("/admin/notifications/settings/sending")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Sending(int version, bool? sendingEnabled)
    {
        // A refused save shows the settings form again.
        Response.NoStore();

        if (sendingEnabled is null)
        {
            return View(new NotifySendingFormModel
            {
                Version = version, Error = "Select whether the system should send emails",
                WaitingEmails = await outbox.CountWaitingAsync()
            });
        }

        var result = await settingsStore.SetSendingAsync(sendingEnabled.Value, version, currentUser.UserId ?? "unknown");
        if (result.ConcurrencyConflict)
        {
            return View(new NotifySendingFormModel
            {
                Version = result.NewVersion, SendingEnabled = sendingEnabled, Error = ConcurrencyMessage,
                WaitingEmails = await outbox.CountWaitingAsync()
            });
        }

        TempData[BannerHeadingKey] = sendingEnabled.Value ? "Email sending turned on" : "Email sending turned off";
        TempData[BannerBodyKey] = sendingEnabled.Value
            ? await SendingOnMessageAsync()
            : "Emails already being handed to GOV.UK Notify may still go out over the next minute.";
        TempData[BannerIsSuccessKey] = true;
        return Redirect("/admin/notifications/settings");
    }

    [HttpGet("/admin/notifications/settings/unconfirmed-signups")]
    [RequiresNoStore]
    public async Task<IActionResult> UnconfirmedSignups()
    {
        // Every settings page is no-store, so no page of this area stays in a shared cache.
        Response.NoStore();

        var (storedEnabled, storedDays) = await StoredPurgeValuesAsync();
        return View(new NotifyUnconfirmedSignupsFormModel
        {
            DeleteEnabled = await settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled),
            Days = UnconfirmedSignupPurgeRules.ClampDays(
                await settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays), ConfirmationLifetime).ToString(),
            Version = PurgeVersion(storedEnabled, storedDays),
            MinDays = UnconfirmedSignupPurgeRules.MinDays(ConfirmationLifetime)
        });
    }

    // These two values live in the settings table, which has no row version. The version is the
    // stored values the form loaded with. The service saves only when they are still stored, in
    // one step, so a save after somebody else's change is refused.
    private async Task<(string Enabled, string Days)> StoredPurgeValuesAsync() =>
        (await settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled),
         await settings.GetValueAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays));

    private static string PurgeVersion(string enabled, string days) => $"{enabled}:{days}";

    // The two values save together or not at all. SettingService writes them through the audited
    // settings table, so each change is recorded with who made it.
    [HttpPost("/admin/notifications/settings/unconfirmed-signups")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> UnconfirmedSignups(string? version, string? deleteEnabled, string? days)
    {
        // A refused save shows the settings form again.
        Response.NoStore();

        var enabled = string.Equals(deleteEnabled, "true", StringComparison.OrdinalIgnoreCase);
        var validation = UnconfirmedSignupPurgeRules.ValidateDays(days, ConfirmationLifetime);
        if (!validation.IsValid)
        {
            var (storedEnabled, storedDays) = await StoredPurgeValuesAsync();
            return View(new NotifyUnconfirmedSignupsFormModel
            {
                DeleteEnabled = enabled, Days = days, DaysError = validation.Error,
                Version = version ?? PurgeVersion(storedEnabled, storedDays),
                MinDays = UnconfirmedSignupPurgeRules.MinDays(ConfirmationLifetime)
            });
        }

        var loaded = version?.Split(':', 2);
        var saved = loaded is { Length: 2 } && await settings.SaveManyIfUnchangedAsync(
            new Dictionary<string, string?>
            {
                [SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled] = loaded[0],
                [SettingKeys.NotificationsUnconfirmedSignupPurgeDays] = loaded[1]
            },
            new Dictionary<string, string?>
            {
                [SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled] = enabled ? "true" : "false",
                [SettingKeys.NotificationsUnconfirmedSignupPurgeDays] = validation.Days!.Value.ToString()
            });
        if (!saved)
        {
            var (currentEnabled, currentDays) = await StoredPurgeValuesAsync();
            return View(new NotifyUnconfirmedSignupsFormModel
            {
                DeleteEnabled = enabled, Days = days, Version = PurgeVersion(currentEnabled, currentDays),
                Error = ConcurrencyMessage, MinDays = UnconfirmedSignupPurgeRules.MinDays(ConfirmationLifetime)
            });
        }

        TempData[BannerHeadingKey] = "Unconfirmed sign-up settings saved";
        TempData[BannerIsSuccessKey] = true;
        return Redirect("/admin/notifications/settings");
    }

    [HttpPost("/admin/notifications/settings/verify")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Verify(CancellationToken cancellationToken)
    {
        Response.NoStore();

        var result = await keyVerifier.VerifyAsync(currentUser.UserId ?? "unknown", cancellationToken);

        var (heading, body, isSuccess) = result.Status switch
        {
            NotifyVerifyStatus.Works => (
                "The API key works", "GOV.UK Notify accepted the key and found the email template.", true),
            NotifyVerifyStatus.WorksNoTemplate => (
                "The API key works", "GOV.UK Notify accepted the key. Add the email template ID so emails can be sent.", true),
            NotifyVerifyStatus.KeyRejected => (
                "GOV.UK Notify did not accept the API key", "Check the key has not been revoked.", false),
            NotifyVerifyStatus.TemplateNotFound => (
                "GOV.UK Notify could not find the email template",
                "Check the template ID belongs to the same GOV.UK Notify service as the API key.", false),
            NotifyVerifyStatus.TemplateWrongShape => (
                "The email template is not set up correctly",
                "Its subject must be ((subject)) and its body must be ((body)).", false),
            NotifyVerifyStatus.Unreachable => (
                "GOV.UK Notify could not be reached", "Try again later.", false),
            NotifyVerifyStatus.NoKey => ("There is no API key to check", (string?)null, false),
            NotifyVerifyStatus.RateLimited => (
                "You have checked the API key too many times", RateLimitedBody(result), false),
            _ => ("Could not check the API key", (string?)null, false)
        };

        TempData[BannerHeadingKey] = heading;
        TempData[BannerBodyKey] = body;
        TempData[BannerIsSuccessKey] = isSuccess;
        return Redirect("/admin/notifications/settings");
    }

    private static string RateLimitedBody(NotifyVerifyResult result)
    {
        // The verifier gives the reset time. Without it the page does not guess one.
        if (result.ResetsAtUtc is not { } resets)
        {
            return $"You have checked the API key {result.LimitValue} times in the last hour. Try again later.";
        }

        var time = DateTime.SpecifyKind(resets, DateTimeKind.Utc).ToString("h:mmtt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
        return $"You have checked the API key {result.LimitValue} times in the last hour. Try again after {time} UTC.";
    }
}
