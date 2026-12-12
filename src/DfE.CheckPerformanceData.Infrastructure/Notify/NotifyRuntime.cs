using System.Security.Cryptography;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Whether this environment's configuration chooses the fake Notify client (<c>Notify:UseFake</c>),
/// resolved once at registration time and handed to NotifyRuntime as a plain value rather than
/// IConfiguration itself — IConfiguration is not guaranteed to be registered as a service (a
/// composition test that builds a bare ServiceCollection, rather than going through
/// WebApplication.CreateBuilder, has no reason to add it), whereas every other value this module
/// reads from configuration already flows in the same way, through IOptions&lt;T&gt; bound once at
/// registration.
/// </summary>
public sealed record NotifyUseFakeSetting(bool Value);

/// <summary>
/// Scoped: reads the admin settings row once per scope (a web request or one outbox pass), merges
/// it with the bound configuration, resolves the mode through NotifyModeResolver, and memoises the
/// result for the rest of the scope. Logs when the resolved mode differs from the last one this
/// process logged, once per process, never a value.
/// </summary>
public sealed class NotifyRuntime : INotifyRuntime
{
    private const string ProtectorName = "DfE.CheckPerformanceData.Notify.ApiKey.v1";

    // -1: nothing logged yet this process. Written and compared through Interlocked so a mode
    // change is logged exactly once even when two scopes resolve it at the same moment.
    private static int _lastLoggedMode = -1;

    // 0/1: whether any scope has already logged the stored key being undecryptable. Every scope
    // that reads the same unreadable row would otherwise log it again — the outbox alone does
    // this once per drain pass, forever, until someone re-enters the key.
    private static int _decryptErrorLogged;

    private readonly INotifyServiceSettingsStore _settingsStore;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly IOptions<NotifySettings> _configuredSettings;
    private readonly NotifyUseFakeSetting _useFake;
    private readonly NotifyClientCache _clientCache;
    private readonly ILogger<NotifyRuntime> _logger;
    private readonly ILogger<DevConsoleNotifyEmailClient> _mockClientLogger;
    private readonly IDevNotifyCapture _devCapture;

    private NotifyRuntimeState? _state;
    private string? _effectiveRawKey;

    public NotifyRuntime(
        INotifyServiceSettingsStore settingsStore,
        IDataProtectionProvider dataProtection,
        IOptions<NotifySettings> configuredSettings,
        NotifyUseFakeSetting useFake,
        NotifyClientCache clientCache,
        ILogger<NotifyRuntime> logger,
        ILogger<DevConsoleNotifyEmailClient> mockClientLogger,
        IDevNotifyCapture devCapture)
    {
        _settingsStore = settingsStore;
        _dataProtection = dataProtection;
        _configuredSettings = configuredSettings;
        _useFake = useFake;
        _clientCache = clientCache;
        _logger = logger;
        _mockClientLogger = mockClientLogger;
        _devCapture = devCapture;
    }

    public async Task<NotifyRuntimeState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        await ResolveAsync(cancellationToken);
        return _state!;
    }

    // Not memoised: the outbox asks before each email, so turning sending off stops a pass in flight.
    public Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default) =>
        _settingsStore.IsSendingEnabledAsync(cancellationToken);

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
            var capture = state.KeySource == ValueSource.None ? _devCapture : null;
            var mockClient = new DevConsoleNotifyEmailClient(_mockClientLogger, capture);
            return new NotifyChannel(mockClient, null, IsMocked: true, state.MockReason, state.TemplateId, state.ReplyToId);
        }

        var client = _clientCache.GetOrCreate(_effectiveRawKey);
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

        var snapshot = await _settingsStore.GetAsync(cancellationToken);
        var configured = _configuredSettings.Value;
        var useFake = _useFake.Value;

        var adminKeyState = AdminKeyState.None;
        NotifyApiKeyParts? adminParts = null;
        string? adminRawKey = null;

        if (snapshot.HasApiKey)
        {
            try
            {
                var raw = _dataProtection.CreateProtector(ProtectorName).Unprotect(snapshot.ApiKeyProtected!);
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
                    _logger.LogError(ex, "The stored GOV.UK Notify API key could not be decrypted.");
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
            _logger.LogInformation(
                "GOV.UK Notify mode is now {Mode} ({ServiceLabel}).", state.Mode, state.ServiceLabel);
        }
        else
        {
            _logger.LogWarning(
                "GOV.UK Notify mode is now {Mode}; email will not be sent for real until this changes.",
                state.Mode);
        }
    }
}
