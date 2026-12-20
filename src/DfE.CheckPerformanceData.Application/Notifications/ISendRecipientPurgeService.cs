namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes the recipient rows of notification sends that finished long ago. A recipient row links
/// a subscriber to one email, so it is kept only for the retention period.
/// </summary>
public interface ISendRecipientPurgeService
{
    /// <summary>
    /// Deletes the recipient rows of every send that finished before
    /// <paramref name="finishedBeforeUtc"/>, in batches, and checks the token between batches. A row
    /// that is waiting or in progress is never deleted. Each send that loses rows records when.
    /// Also deletes, first, the finished digest items created before the cutoff. An item that waits
    /// for a summary, or whose summary row can still be sent, is kept.
    /// Returns how many recipient rows were deleted.
    /// </summary>
    Task<int> PurgeAsync(DateTime finishedBeforeUtc, CancellationToken cancellationToken = default);
}
