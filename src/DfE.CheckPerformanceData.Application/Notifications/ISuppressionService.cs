namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One suppressed address, for the admin screen.</summary>
public sealed record SuppressedSubscriber(
    Guid SubscriberId, string Email, string Reason, DateTime SuppressedAtUtc,
    bool SignedIn, DateTime? PreviouslyClearedAtUtc);

/// <summary>
/// Lets an administrator see, and lift, the addresses <see cref="IDeliveryStatusReconciler"/> has
/// automatically suppressed.
/// </summary>
public interface ISuppressionService
{
    Task<int> CountAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SuppressedSubscriber>> ListAsync(
        int page, int pageSize, CancellationToken cancellationToken = default);

    Task<SuppressedSubscriber?> GetAsync(Guid subscriberId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lifts suppression for every subscriber row sharing this one's address. False when the
    /// subscriber is unknown or was not suppressed — nothing is written or audited either way.
    /// </summary>
    Task<bool> UnsuppressAsync(Guid subscriberId, string? userId, CancellationToken cancellationToken = default);
}
