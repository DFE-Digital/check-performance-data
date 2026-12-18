using System.Security.Cryptography;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Scoped: reads the admin settings row once per scope (a web request or one outbox pass), merges
/// it with the bound configuration, resolves the mode through NotifyModeResolver, and memoises the
/// result for the rest of the scope. Logs when the resolved mode differs from the last one this
/// process logged, once per process, never a value.
/// </summary>
public sealed class NotifyRuntime(
    INotifyServiceSettingsStore settingsStore,
    IDataProtectionProvider dataProtection,
    IOptions<NotifySettings> configuredSettings,
    NotifyUseFakeSetting useFake,
    NotifyClientCache clientCache,
    ILogger<NotifyRuntime> logger,
    ILogger<DevConsoleNotifyEmailClient> mockClientLogger,
    IDevNotifyCapture devCapture) : INotifyRuntime
{
    private const string ProtectorName = "DfE.CheckPerformanceData.Notify.ApiKey.v1";

    // -1: nothing logged yet this process. Written and compared through Interlocked so a mode
    // change is logged exactly once even when two scopes resolve it at the same moment.
    private static int _lastLoggedMode = -1;

    // 0/1: whether any scope has already logged the stored key being undecryptable. Every scope
    // that reads the same unreadable row would otherwise log it again — the outbox alone does
    // this once per drain pass, forever, until someone re-enters the key.
    private static int _decryptErrorLogged;

    private readonly NotifyUseFakeSetting _useFake = useFake;

    private NotifyRuntimeState? _state;
    private string? _effectiveRawKey;

    public async Task<NotifyRuntimeState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        await ResolveAsync(cancellationToken);
        return _state!;
    }

    // Resolved again from one fresh read of the settings. The effective key and the state are
    // replaced together, so the next channel is built from the key this state names.
    public async Task<NotifyRuntimeState> RefreshAsync(CancellationToken cancellationToken = default)
    {
        _state = null;
        await ResolveAsync(cancellationToken);
        return _state!;
    }

    // Not memoised: the outbox asks before each email, so turning sending off stops a pass in flight.
    public Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default) =>
        settingsStore.IsSendingEnabledAsync(cancellationToken);

    public async Task<NotifyChannel> GetChannelAsync(
        NotifyChannelPurpose purpose, CancellationToken cancellationToken = default)
    {
        await ResolveAsync(cancellationToken);
        var state = _state!;

        // Delivery is governed by the switch and the mode; Preview and Status use the real client
        // whenever any effective key exists, because neither of them sends anything.
        var useRealClient = purpose == NotifyChannelPurpose.Delivery
            ? state.DirectSends == DirectSendBehaviour.Send
            : state.KeySource != ValueSource.None;

        if (!useRealClient || _effectiveRawKey is null)
        {
            // The development capture keeps real links, so the fake gets it only while no real
            // key is in use. A real key with delivery mocked (sending off, say) captures nothing.
            var capture = state.KeySource == ValueSource.None ? devCapture : null;
            var mockClient = new DevConsoleNotifyEmailClient(mockClientLogger, capture);
            return new NotifyChannel(mockClient, null, IsMocked: true, state.MockReason, state.TemplateId, state.ReplyToId);
        }

        var client = clientCache.GetOrCreate(_effectiveRawKey);
        return new NotifyChannel(
            client,
            purpose == NotifyChannelPurpose.Status ? client : null,
            IsMocked: false,
            MockReason: null,
            state.TemplateId,
            state.ReplyToId);
    }

    private async Task ResolveAsync(CancellationToken cancellationToken)
    {
        if (_state is not null) return;

        var snapshot = await settingsStore.GetAsync(cancellationToken);
        var configured = configuredSettings.Value;
        var useFake = _useFake.Value;

        var adminKeyState = AdminKeyState.None;
        NotifyApiKeyParts? adminParts = null;
        string? adminRawKey = null;

        if (snapshot.HasApiKey)
        {
            try
            {
                var raw = dataProtection.CreateProtector(ProtectorName).Unprotect(snapshot.ApiKeyProtected!);
                adminKeyState = AdminKeyState.Readable;
                adminParts = new NotifyApiKeyParts(
                    snapshot.ApiKeyName ?? string.Empty, string.Empty, snapshot.ApiKeyLast4 ?? string.Empty);
                adminRawKey = raw;

                // A key that reads fine again means whatever made the stored value unreadable no
                // longer applies (it was re-entered, or the key ring came back) — so a future,
                // genuinely new decrypt failure logs again rather than staying silenced by one
                // that has already been fixed.
                Interlocked.Exchange(ref _decryptErrorLogged, 0);
            }
            catch (CryptographicException ex)
            {
                if (Interlocked.Exchange(ref _decryptErrorLogged, 1) == 0)
                {
                    logger.LogError(ex, "The stored GOV.UK Notify API key could not be decrypted.");
                }

                adminKeyState = AdminKeyState.Unreadable;
            }
        }

        var inputs = new NotifyResolverInputs(
            AdminKeyState: adminKeyState,
            AdminKeyParts: adminParts,
            ConfiguredApiKey: configured.ApiKey,
            UseFake: useFake,
            AdminTemplateId: snapshot.GenericEmailTemplateId,
            ConfiguredTemplateId: configured.GenericEmailTemplateId,
            AdminReplyToId: snapshot.ReplyToId,
            ConfiguredReplyToId: configured.ReplyToId,
            SendingEnabled: snapshot.SendingEnabled,
            ConfiguredLinkBaseUrl: configured.LinkBaseUrl,
            ConfiguredServiceLabel: configured.ServiceLabel);

        var state = NotifyModeResolver.Resolve(inputs);

        _effectiveRawKey = state.KeySource switch
        {
            ValueSource.Admin => adminRawKey,
            ValueSource.Configuration => configured.ApiKey,
            _ => null
        };

        LogModeChangeOnce(state);
        _state = state;
    }

    private void LogModeChangeOnce(NotifyRuntimeState state)
    {
        var modeValue = (int)state.Mode;
        var previouslyLogged = Interlocked.Exchange(ref _lastLoggedMode, modeValue);
        if (previouslyLogged == modeValue) return;

        if (state.Mode == NotifyMode.Live)
        {
            logger.LogInformation(
                "GOV.UK Notify mode is now {Mode} ({ServiceLabel}).", state.Mode, state.ServiceLabel);
        }
        else
        {
            logger.LogWarning(
                "GOV.UK Notify mode is now {Mode}; email will not be sent for real until this changes.",
                state.Mode);
        }
    }
}
