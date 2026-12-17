namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Lets an administrator see, and lift, the addresses <see cref="IDeliveryStatusReconciler"/> has
/// automatically suppressed.
/// </summary>
public interface ISuppressionService
{
    /// <summary>Distinct suppressed addresses — the same definition the statistics dashboard tile
    /// and the mailing-list admin screens use, so every place that reports "how many addresses are
    /// suppressed" agrees.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>Suppressed subscriber rows — one per subscriber, which can exceed the address count
    /// above when an address is shared. Used to page the row-level admin list, which lists rows.</summary>
    Task<int> CountRowsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SuppressedSubscriber>> ListAsync(
        int page, int pageSize, CancellationToken cancellationToken = default);

    Task<SuppressedSubscriber?> GetAsync(Guid subscriberId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lifts suppression for every subscriber row sharing this one's address, unless one of them is
    /// a "keep, never contact" row — see <see cref="UnsuppressOutcome.RefusedBlocked"/>. Nothing is
    /// written or audited unless the outcome is <see cref="UnsuppressOutcome.Lifted"/>.
    /// <paramref name="expectedEmail"/>, when given, is the address the operator was shown; if the
    /// row now holds a different one nothing is written (<see cref="UnsuppressOutcome.AddressChanged"/>).
    /// </summary>
    Task<UnsuppressResult> UnsuppressAsync(
        Guid subscriberId, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// An administrator turning emails to this address off — every subscriber row sharing it,
    /// suppressed with reason "manual" and one audit row each carrying no address. False when the
    /// subscriber is unknown or the address is already suppressed for any reason.
    /// <paramref name="expectedEmail"/>, when given, is the address the operator was shown; if the
    /// row now holds a different one nothing is written (<see cref="SuppressOutcome.AddressChanged"/>).
    /// </summary>
    Task<SuppressOutcome> SuppressAsync(
        Guid subscriberId, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default);

    /// <summary>Distinct addresses currently suppressed for reason "manual" — the count shown as a
    /// hint on the suppressed-addresses tile.</summary>
    Task<int> CountManualAsync(CancellationToken cancellationToken = default);
}
