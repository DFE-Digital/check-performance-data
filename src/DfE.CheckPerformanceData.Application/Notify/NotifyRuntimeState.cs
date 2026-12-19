namespace DfE.CheckPerformanceData.Application.Notify;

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
    bool ConfiguredKeyFallback = false,
    NotifyApiKeyParts? ConfiguredKey = null)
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
