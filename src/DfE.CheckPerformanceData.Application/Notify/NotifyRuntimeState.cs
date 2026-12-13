namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>Why the effective Notify configuration isn't ready to send for real.</summary>
public enum NotifyMode
{
    /// <summary>Sending is on, a key and a template id are both available, and the link base is
    /// a usable absolute address. Direct sends go through Notify; the outbox drains.</summary>
    Live,

    /// <summary>The admin sending switch is off. Takes precedence over every other reason.</summary>
    SendingOff,

    /// <summary>Sending is on, but there is no usable API key from any source.</summary>
    NoKey,

    /// <summary>An admin key is stored but cannot be decrypted, and configuration offers no
    /// usable fallback.</summary>
    KeyUnreadable,

    /// <summary>A usable key exists, but no effective email template id does.</summary>
    NoTemplate,

    /// <summary>A key and a template id are both usable, but this environment's configured link
    /// base is not an absolute http(s) address, so a built link would be dead on arrival.</summary>
    NoLinkBase
}

/// <summary>Same shape as <see cref="NotifyMode"/>, minus <see cref="NotifyMode.Live"/> — the
/// reason a mocked send or a held outbox row gives for not having gone out for real.</summary>
public enum NotifyMockReason { SendingOff, NoKey, KeyUnreadable, NoTemplate, NoLinkBase }

/// <summary>Where an effective value came from.</summary>
public enum ValueSource { Admin, Configuration, None }

public enum DirectSendBehaviour { Send, Mock }

public enum OutboxBehaviour { Send, Simulate, Hold }

/// <summary>Whether the admin-entered API key is usable, as far as the resolver is concerned —
/// built from whatever NotifyRuntime found when it tried to read and decrypt the stored value.</summary>
public enum AdminKeyState { None, Readable, Unreadable }

/// <summary>Everything NotifyModeResolver needs to decide the effective Notify configuration for
/// one resolution — one settings-row read, merged with the bound <see cref="NotifySettings"/>.</summary>
public sealed record NotifyResolverInputs(
    AdminKeyState AdminKeyState,
    NotifyApiKeyParts? AdminKeyParts,
    string? ConfiguredApiKey,
    bool UseFake,
    string? AdminTemplateId,
    string? ConfiguredTemplateId,
    string? AdminReplyToId,
    string? ConfiguredReplyToId,
    bool SendingEnabled,
    string? ConfiguredLinkBaseUrl,
    string? ConfiguredServiceLabel);

/// <summary>
/// The effective Notify configuration for one resolution, and the two derived behaviours
/// everything else in the module acts on. Built by <see cref="NotifyModeResolver"/>, a pure
/// function, so every combination of inputs can be tested with a table rather than a live host.
/// </summary>
public sealed record NotifyRuntimeState(
    NotifyMode Mode,
    ValueSource KeySource,
    string? KeyName,
    string? KeyLast4,
    string? TemplateId,
    ValueSource TemplateIdSource,
    string? ReplyToId,
    ValueSource ReplyToIdSource,
    bool SendingEnabled,
    string ServiceLabel,
    IReadOnlyList<string> ConfiguredValueWarnings,
    DirectSendBehaviour DirectSends,
    OutboxBehaviour Outbox,
    bool LinkBaseValid = true,
    bool AdminKeyUnreadable = false,
    bool ConfiguredKeyFallback = false)
{
    public const string UnlabelledLiveLabel = "Unlabelled GOV.UK Notify service";
    public const string UnlabelledNotSendingLabel = "No GOV.UK Notify service";

    public bool IsLive => Mode == NotifyMode.Live;

    public NotifyMockReason? MockReason => Mode switch
    {
        NotifyMode.Live => null,
        NotifyMode.SendingOff => NotifyMockReason.SendingOff,
        NotifyMode.NoKey => NotifyMockReason.NoKey,
        NotifyMode.KeyUnreadable => NotifyMockReason.KeyUnreadable,
        NotifyMode.NoTemplate => NotifyMockReason.NoTemplate,
        NotifyMode.NoLinkBase => NotifyMockReason.NoLinkBase,
        _ => null
    };
}
