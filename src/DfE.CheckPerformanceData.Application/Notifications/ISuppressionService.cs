namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One suppressed address, for the admin screen.</summary>
public sealed record SuppressedSubscriber(
    Guid SubscriberId, string Email, string Reason, DateTime SuppressedAtUtc,
    bool SignedIn, DateTime? PreviouslyClearedAtUtc);

/// <summary>What an unsuppress attempt did.</summary>
public enum UnsuppressOutcome
{
    /// <summary>Every suppressed row for the address is lifted.</summary>
    Lifted,

    /// <summary>The subscriber is unknown, or the address was not suppressed — nothing to do.</summary>
    NothingToLift,

    /// <summary>
    /// Refused: one of the address's rows is a bare "keep, never contact again" row left by an
    /// erasure request. Lifting it would undo that request without the person asking again, so
    /// nothing is written — the address has to be erased before it can be mailed again.
    /// </summary>
    RefusedBlocked
}

/// <summary><see cref="UnsuppressOutcome"/> plus the address, when known, so a caller can still
/// name it in a banner regardless of which outcome this was.</summary>
public sealed record UnsuppressResult(UnsuppressOutcome Outcome, string? Email);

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
    /// </summary>
    Task<UnsuppressResult> UnsuppressAsync(
        Guid subscriberId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// An administrator turning emails to this address off — every subscriber row sharing it,
    /// suppressed with reason "manual" and one audit row each carrying no address. False when the
    /// subscriber is unknown or the address is already suppressed for any reason.
    /// </summary>
    Task<bool> SuppressAsync(Guid subscriberId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Distinct addresses currently suppressed for reason "manual" — the count shown as a
    /// hint on the suppressed-addresses tile.</summary>
    Task<int> CountManualAsync(CancellationToken cancellationToken = default);
}
