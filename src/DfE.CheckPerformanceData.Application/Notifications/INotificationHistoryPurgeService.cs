namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes old notification history: the headers of sends that finished long ago, and old
/// subscription events. The send history and the statistics page read these rows, so they are
/// kept for the history retention period. That period is longer than the widest range of the
/// statistics page.
/// </summary>
public interface INotificationHistoryPurgeService
{
    /// <summary>
    /// Deletes, in batches, every send header that finished or was stopped before
    /// <paramref name="cutoffUtc"/> and has no recipient row or digest item left, and every
    /// subscription event that occurred before <paramref name="cutoffUtc"/>. Checks the token
    /// between batches. Returns how many of each were deleted.
    /// </summary>
    Task<NotificationHistoryPurgeResult> PurgeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);
}

/// <summary>How many send headers and subscription events one purge run deleted.</summary>
public sealed record NotificationHistoryPurgeResult(int Sends, int Events);
