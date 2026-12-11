namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes subscriber tokens that have passed their expiry. An expired token already does nothing,
/// so this only stops the table keeping a hash for every link ever sent.
/// </summary>
public interface ISubscriberTokenPurgeService
{
    /// <summary>
    /// Deletes every token whose expiry is before <paramref name="nowUtc"/>, in batches, and checks
    /// the token between batches. A token with no expiry is never deleted. Returns how many were deleted.
    /// </summary>
    Task<int> PurgeExpiredAsync(DateTime nowUtc, CancellationToken cancellationToken = default);
}
