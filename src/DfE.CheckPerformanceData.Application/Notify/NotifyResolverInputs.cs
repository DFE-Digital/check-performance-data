namespace DfE.CheckPerformanceData.Application.Notify;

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
