namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes rate-limit rows whose window has ended, so the table does not grow for ever with one row
/// for every address and client that ever hit a limit.
/// </summary>
public interface IRateLimitPurgeService
{
    /// <summary>
    /// Deletes every row whose window opened before <paramref name="cutoffUtc"/>, in batches, and
    /// checks the token between batches. Returns how many rows were deleted.
    /// </summary>
    Task<int> PurgeEndedWindowsAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);
}
