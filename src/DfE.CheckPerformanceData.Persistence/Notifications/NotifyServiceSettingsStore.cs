using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Reads and writes the single admin-entered Notify configuration row. The API key is protected
/// with the shared Data Protection key ring before it is stored — only the ciphertext ever
/// reaches the database — and every change is written as its own explicit AuditEntry with no key
/// material in it, because the row itself is excluded from PortalDbContext's automatic audit.
/// </summary>
public sealed class NotifyServiceSettingsStore : INotifyServiceSettingsStore
{
    private const string ProtectorName = "DfE.CheckPerformanceData.Notify.ApiKey.v1";
    private const short RowId = 1;
    private const string AuditEntityType = "NotifyServiceSettings";

    private readonly IPortalDbContext _dbContext;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly TimeProvider _clock;

    public NotifyServiceSettingsStore(
        IPortalDbContext dbContext, IDataProtectionProvider dataProtection, TimeProvider clock)
    {
        _dbContext = dbContext;
        _dataProtection = dataProtection;
        _clock = clock;
    }

    public async Task<NotifyServiceSettingsSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        var row = await RowAsync(cancellationToken);

        return new NotifyServiceSettingsSnapshot(
            Version: row.Version,
            HasApiKey: !string.IsNullOrEmpty(row.ApiKeyProtected),
            ApiKeyProtected: row.ApiKeyProtected,
            ApiKeyName: row.ApiKeyName,
            ApiKeyLast4: row.ApiKeyLast4,
            ApiKeySetAtUtc: row.ApiKeySetAtUtc,
            ApiKeySetBy: row.ApiKeySetBy,
            GenericEmailTemplateId: row.GenericEmailTemplateId?.ToString(),
            ReplyToId: row.ReplyToId?.ToString(),
            SendingEnabled: row.SendingEnabled);
    }

    // A projection, not the tracked row: a row already loaded in this scope would give back the
    // value it had then, and the outbox asks this to see a switch made since.
    public Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default) =>
        _dbContext.NotifyServiceSettings
            .Where(x => x.Id == RowId)
            .Select(x => x.SendingEnabled)
            .SingleAsync(cancellationToken);

    public async Task<NotifySettingsSaveResult> SetApiKeyAsync(
        string rawApiKey, int expectedVersion, string userId, CancellationToken cancellationToken = default)
    {
        if (!NotifyApiKeyFormat.TryParse(rawApiKey, out var parts))
        {
            throw new ArgumentException("The API key is not in a valid GOV.UK Notify format.", nameof(rawApiKey));
        }

        var row = await RowAsync(cancellationToken);
        if (row.Version != expectedVersion) return NotifySettingsSaveResult.Conflict(row.Version);

        var replacedLast4 = row.ApiKeyLast4;
        var now = _clock.GetUtcNow().UtcDateTime;

        row.ApiKeyProtected = _dataProtection.CreateProtector(ProtectorName).Protect(rawApiKey.Trim());
        row.ApiKeyName = parts!.Name;
        row.ApiKeyLast4 = parts.Last4;
        row.ApiKeySetAtUtc = now;
        row.ApiKeySetBy = userId;

        return await SaveAsync(row, userId, now, "ApiKeySet",
            JsonSerializer.Serialize(new { keyName = parts.Name, last4 = parts.Last4, replacedLast4 }),
            cancellationToken);
    }

    public async Task<NotifySettingsSaveResult> RemoveApiKeyAsync(
        int expectedVersion, string userId, bool fallsBackToConfiguration,
        CancellationToken cancellationToken = default)
    {
        var row = await RowAsync(cancellationToken);
        if (row.Version != expectedVersion) return NotifySettingsSaveResult.Conflict(row.Version);

        var removedLast4 = row.ApiKeyLast4;
        var now = _clock.GetUtcNow().UtcDateTime;

        row.ApiKeyProtected = null;
        row.ApiKeyName = null;
        row.ApiKeyLast4 = null;
        row.ApiKeySetAtUtc = null;
        row.ApiKeySetBy = null;

        return await SaveAsync(row, userId, now, "ApiKeyRemoved",
            JsonSerializer.Serialize(new { removedLast4, fallsBackToConfiguration }),
            cancellationToken);
    }

    public async Task<NotifySettingsSaveResult> SetIdsAsync(
        string? genericEmailTemplateId, string? replyToId, int expectedVersion, string userId,
        CancellationToken cancellationToken = default)
    {
        var row = await RowAsync(cancellationToken);
        if (row.Version != expectedVersion) return NotifySettingsSaveResult.Conflict(row.Version);

        var templateGuid = ParseOrNull(genericEmailTemplateId);
        var replyToGuid = ParseOrNull(replyToId);
        var now = _clock.GetUtcNow().UtcDateTime;

        var payload = JsonSerializer.Serialize(new
        {
            genericTemplateId = new { from = row.GenericEmailTemplateId, to = templateGuid },
            replyToId = new { from = row.ReplyToId, to = replyToGuid }
        });

        row.GenericEmailTemplateId = templateGuid;
        row.ReplyToId = replyToGuid;

        return await SaveAsync(row, userId, now, "IdsChanged", payload, cancellationToken);
    }

    public async Task<NotifySettingsSaveResult> SetSendingAsync(
        bool enabled, int expectedVersion, string userId, CancellationToken cancellationToken = default)
    {
        var row = await RowAsync(cancellationToken);
        if (row.Version != expectedVersion) return NotifySettingsSaveResult.Conflict(row.Version);

        var now = _clock.GetUtcNow().UtcDateTime;
        row.SendingEnabled = enabled;

        return await SaveAsync(
            row, userId, now, enabled ? "SendingTurnedOn" : "SendingTurnedOff",
            JsonSerializer.Serialize(new { modeAfter = enabled ? "On" : "Off" }), cancellationToken);
    }

    private async Task<NotifySettingsSaveResult> SaveAsync(
        NotifyServiceSettingsRow row, string userId, DateTime now, string action, string payload,
        CancellationToken cancellationToken)
    {
        row.UpdatedAtUtc = now;
        row.UpdatedBy = userId;
        row.Version += 1;

        _dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = AuditEntityType,
            EntityId = RowId.ToString(),
            Action = action,
            NewValues = payload,
            Timestamp = now,
            UserId = userId
        });

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another save landed between our read and our write. EF's generated UPDATE included
            // the version we loaded in its WHERE clause and matched zero rows, so nothing here
            // was written — re-read to report the version the caller should retry against. The
            // refused change and its audit entry must not stay tracked for the next save.
            _dbContext.ChangeTracker.RejectPendingChanges();
            var current = await _dbContext.NotifyServiceSettings.AsNoTracking()
                .Select(x => x.Version)
                .SingleAsync(cancellationToken);
            return NotifySettingsSaveResult.Conflict(current);
        }

        return NotifySettingsSaveResult.Saved(row.Version);
    }

    private async Task<NotifyServiceSettingsRow> RowAsync(CancellationToken cancellationToken) =>
        await _dbContext.NotifyServiceSettings.SingleAsync(x => x.Id == RowId, cancellationToken);

    private static Guid? ParseOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Guid.Parse(value);
}
