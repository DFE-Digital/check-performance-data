namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Erases every trace of one email address on request: every subscriber row sharing it, their
/// mailing-list and page subscriptions, and their confirmation/unsubscribe tokens. Send history is
/// kept, anonymised — see the recipient FK's ON DELETE SET NULL — so statistics and delivery
/// outcomes survive the person who received them.
/// </summary>
public interface ISubscriberErasureService
{
    /// <summary>Null when the id does not exist.</summary>
    Task<ErasurePreview?> PreviewAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// <paramref name="keepBlocked"/> true inserts one fresh, bare, suppressed row afterwards so
    /// the address is never emailed again; false forgets the address completely, and a later
    /// sign-up is treated as a new person.
    /// <paramref name="expectedEmail"/>, when given, is the address the operator was shown. If the
    /// row now holds a different one nothing is erased (<see cref="ErasureResult.AddressChanged"/>):
    /// erasure cannot be undone, so it never widens to an address the operator did not review.
    /// </summary>
    Task<ErasureResult> EraseAsync(
        Guid id, bool keepBlocked, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default);
}
