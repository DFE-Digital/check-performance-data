using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// One notification GOV.UK Notify is tracking under a given client reference.
/// <paramref name="EmailAddress"/> is the address Notify sent to, when Notify gives it.
/// </summary>
public sealed record NotifyMessageStatus(
    string Id, string Status, DateTime? CompletedAtUtc, string? EmailAddress = null);

/// <summary>One page of statuses, newest first.</summary>
public sealed record NotifyStatusPage(IReadOnlyList<NotifyMessageStatus> Messages, bool HasMore);

/// <summary>
/// Reads delivery statuses back from GOV.UK Notify by the client reference a send stamped on every
/// message it sent — the outbound half lives on <see cref="INotifyEmailClient"/>, this is the
/// read-back half. Kept as a separate interface rather than widening the send seam: every existing
/// substitute of the send path would otherwise have to grow a method it never calls, and this read
/// has a different fake (database-backed, not console output).
/// </summary>
public interface INotifyDeliveryStatusClient
{
    /// <summary>
    /// One page (at most 250, newest first) of email notifications carrying this client reference,
    /// older than the given Notify id. Notify only returns messages inside its own retention window
    /// (seven days by default) — a reference wholly outside that window comes back empty.
    /// </summary>
    Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
        string reference, string? olderThanId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The current status of one notification, by its Notify id. Null when Notify has no record of
    /// it, which is the case once the message is past Notify's retention window.
    /// </summary>
    Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
        string notifyId, CancellationToken cancellationToken = default);
}
