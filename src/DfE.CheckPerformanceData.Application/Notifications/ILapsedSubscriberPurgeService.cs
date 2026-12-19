namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes the subscriber rows of people who get no email updates any more. Someone who leaves
/// every list and unfollows every page keeps a row with their address, name and organisation, and
/// nothing is left to send them. Once nothing has happened on the row for the retention period, it
/// goes.
/// </summary>
public interface ILapsedSubscriberPurgeService
{
    /// <summary>
    /// Deletes, in batches, every subscriber with no list or page membership, no suppression, no
    /// email waiting or in progress, and nothing newer than <paramref name="cutoffUtc"/>: not its
    /// creation, its confirmation, its last sign-in, a subscribe or leave, or a token. Anonymous
    /// sign-ups nobody confirmed are left to <see cref="IUnconfirmedSignupPurgeService"/>, which an
    /// admin controls. The send history and the subscription ledger keep their rows, with the
    /// subscriber link cleared. Returns how many subscribers were deleted.
    /// </summary>
    Task<int> PurgeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);
}
