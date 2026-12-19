namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>The stored recipient-hash key cannot be read with this process's Data Protection key
/// ring. Nothing that hashes a recipient can run until the key ring is fixed or the key is
/// replaced.</summary>
public sealed class RecipientHashKeyUnreadableException(string purpose, Exception inner)
    : InvalidOperationException($"The recipient-hash key '{purpose}' cannot be read with this key ring.", inner);
