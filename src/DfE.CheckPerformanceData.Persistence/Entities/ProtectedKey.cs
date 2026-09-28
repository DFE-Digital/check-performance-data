namespace DfE.CheckPerformanceData.Persistence.Entities;

// One row per generated secret this service manages for itself, rather than through
// configuration or Key Vault — currently just the recipient-hash key. Never auto-audited (see
// AutoAuditAnnotations): the protected value is ciphertext, but audit_entries is append-only with
// no retention purge, and a growing list of old ciphertexts is still something worth not keeping.
// RecipientHashKeyStore writes its own Created/Replaced audit rows instead.
public sealed class ProtectedKey
{
    /// <summary>What this key is for, e.g. "notification-recipient-hash". The primary key.</summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>The key's bytes, protected with Data Protection. Never the raw key.</summary>
    public string ProtectedValue { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}
