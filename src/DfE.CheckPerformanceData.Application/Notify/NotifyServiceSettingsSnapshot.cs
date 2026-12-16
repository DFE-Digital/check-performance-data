namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// The admin-entered Notify configuration, as read back from <c>notify_service_settings</c>.
/// <see cref="ApiKeyProtected"/> is the encrypted payload — only NotifyRuntime (Infrastructure)
/// ever attempts to unprotect it; everything else works from <see cref="HasApiKey"/>,
/// <see cref="ApiKeyName"/> and <see cref="ApiKeyLast4"/>, which never require decrypting anything.
/// </summary>
public sealed record NotifyServiceSettingsSnapshot(
    int Version,
    bool HasApiKey,
    string? ApiKeyProtected,
    string? ApiKeyName,
    string? ApiKeyLast4,
    DateTime? ApiKeySetAtUtc,
    string? ApiKeySetBy,
    string? GenericEmailTemplateId,
    string? ReplyToId,
    bool SendingEnabled);
