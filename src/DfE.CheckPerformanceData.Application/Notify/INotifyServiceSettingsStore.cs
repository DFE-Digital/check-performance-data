namespace DfE.CheckPerformanceData.Application.Notify;

public enum NotifySettingsSaveOutcome { Saved, ConcurrencyConflict }

public sealed record NotifySettingsSaveResult(NotifySettingsSaveOutcome Outcome, int NewVersion)
{
    public bool ConcurrencyConflict => Outcome == NotifySettingsSaveOutcome.ConcurrencyConflict;

    public static NotifySettingsSaveResult Saved(int newVersion) => new(NotifySettingsSaveOutcome.Saved, newVersion);
    public static NotifySettingsSaveResult Conflict(int currentVersion) =>
        new(NotifySettingsSaveOutcome.ConcurrencyConflict, currentVersion);
}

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

/// <summary>
/// The single row of admin-entered Notify configuration: the API key (encrypted), the two ids,
/// and the sending switch, each saved under an optimistic concurrency check against the row's
/// version. Every save writes its own explicit audit entry (see the implementation) — the row
/// itself is excluded from the automatic audit because api_key_protected is ciphertext that must
/// never reach an append-only table with no retention purge.
/// </summary>
public interface INotifyServiceSettingsStore
{
    Task<NotifyServiceSettingsSnapshot> GetAsync(CancellationToken cancellationToken = default);

    Task<NotifySettingsSaveResult> SetApiKeyAsync(
        string rawApiKey, int expectedVersion, string userId, CancellationToken cancellationToken = default);

    /// <summary><paramref name="fallsBackToConfiguration"/> is the caller's own answer to "will
    /// this environment's configuration provide a usable key once the admin one is gone" —
    /// audited as told, never recomputed here, since the store has no configuration to check it
    /// against.</summary>
    Task<NotifySettingsSaveResult> RemoveApiKeyAsync(
        int expectedVersion, string userId, bool fallsBackToConfiguration,
        CancellationToken cancellationToken = default);

    Task<NotifySettingsSaveResult> SetIdsAsync(
        string? genericEmailTemplateId, string? replyToId, int expectedVersion, string userId,
        CancellationToken cancellationToken = default);

    Task<NotifySettingsSaveResult> SetSendingAsync(
        bool enabled, int expectedVersion, string userId, CancellationToken cancellationToken = default);

    /// <summary>Cheap read of just the switch, for callers (the outbox drain) that need nothing else.</summary>
    Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default);
}
