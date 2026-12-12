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
    /// Returns how many rows were deleted.
    /// </summary>
    Task<int> PurgeAsync(DateTime finishedBeforeUtc, CancellationToken cancellationToken = default);
}
