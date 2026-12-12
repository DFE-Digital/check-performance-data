namespace DfE.CheckPerformanceData.Persistence.Entities;

// One row (id = 1, enforced by a check constraint), seeded by the migration so every save is a
// plain UPDATE ... WHERE id = 1 — there is never an insert race. Never auto-audited (see
// AutoAuditAnnotations): api_key_protected is ciphertext, and copying it into the append-only,
// unpurged audit_entries table on every change would be exactly the trap this table exists to
// avoid. NotifyServiceSettingsStore writes its own explicit, value-free audit rows instead.
public sealed class NotifyServiceSettingsRow
{
    public short Id { get; set; } = 1;

    public string? ApiKeyProtected { get; set; }
    public string? ApiKeyName { get; set; }
    public string? ApiKeyLast4 { get; set; }
    public DateTime? ApiKeySetAtUtc { get; set; }
    public string? ApiKeySetBy { get; set; }

    public Guid? GenericEmailTemplateId { get; set; }
    public Guid? ReplyToId { get; set; }

    public bool SendingEnabled { get; set; }

    /// <summary>
    /// The notification outbox claims nothing before this time. The drain sets it when GOV.UK
    /// Notify is unavailable or refuses the API key. It is not an admin setting.
    /// </summary>
    public DateTime? OutboxPausedUntilUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>Concurrency token, incremented in code on every save.</summary>
    public int Version { get; set; }
}
