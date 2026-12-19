namespace DfE.CheckPerformanceData.Persistence.Entities;

// One fixed-window counter (a window opens at the first attempt and resets once it has elapsed).
// Keyed by whatever is being limited — an email address, a client address, an administrator —
// hashed by the caller so no address is stored here in the clear.
//
// A table rather than IDistributedCache because the cache has no atomic increment: a read-modify-
// write races, and the thing being limited is "how many emails can a stranger make this service
// send", so losing a race means extra mail to a third party. A single INSERT ... ON CONFLICT DO
// UPDATE ... RETURNING settles it in one statement, correct across both production replicas.
public sealed class NotificationRateLimit
{
    /// <summary>Hashed identifier of whatever is being limited, prefixed by the limit's name.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>When the current window opened. A window older than the limit's span resets.</summary>
    public DateTime WindowStartUtc { get; set; }

    public int Count { get; set; }
}
