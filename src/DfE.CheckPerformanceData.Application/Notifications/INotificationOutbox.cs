namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The durable fan-out. Rows are written inside the transaction that publishes the page and drained
/// by the worker, so a pod restart part-way through loses nothing and the record of who was reached
/// survives the crash that interrupted it.
/// </summary>
public interface INotificationOutbox
{
    /// <summary>
    /// Creates a send and one recipient row per subscriber, and returns the send id. Writes nothing
    /// and returns null when the audience is empty — an editor pressing notify on a page nobody
    /// follows should not leave a send in the history. <paramref name="pageNodeVersionId"/> is the
    /// page version that the send announces. Only one send that was not stopped can hold a version,
    /// so a second enqueue for it fails with a unique violation.
    /// </summary>
    Task<Guid?> EnqueuePageChangeAsync(
        Guid pageNodeId, string subject, Guid? templateVersionId, string? userId, string? ruleKey,
        bool recipientCeilingConfirmed = false, Guid? pageNodeVersionId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims up to <paramref name="batchSize"/> pending recipients for this worker, skipping rows
    /// another worker holds, and never taking more than <paramref name="sendsPerMinute"/> across
    /// both replicas in any trailing 60-second window. Both production replicas run this loop, so
    /// the claim must be safe under concurrency rather than merely unlikely to collide.
    /// </summary>
    Task<OutboxClaim> ClaimAsync(
        int batchSize, int sendsPerMinute, CancellationToken cancellationToken = default);

    // The three Mark methods change a row only while this worker still holds its claim: the row
    // is Sending, and it carries the claim token that this claim wrote. Every claim writes a new
    // token, so a row that another worker reclaimed after the lease expired no longer matches.
    // Each returns false and changes nothing when the claim is lost. That stops a batch that
    // outlives its lease from writing over the other worker's result, for example putting a Sent
    // row back to Pending.

    /// <param name="mocked">True when this send was logged by the console fake rather than
    /// handed to GOV.UK Notify — a NoKey mode on a UseFake host simulating the outbox.</param>
    Task<bool> MarkSentAsync(
        ClaimedRecipient recipient, string notifyMessageId, bool mocked, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a failure. <paramref name="retryable"/> false parks the row as Failed rather than
    /// backing it off — a 400 from Notify will fail identically however many times it is retried.
    /// A non-null <paramref name="clientReference"/> is stored, so a later retry asks Notify for
    /// the email first. Null keeps the stored one.
    /// </summary>
    Task<bool> MarkFailedAsync(
        ClaimedRecipient recipient, string error, bool retryable, string? clientReference = null,
        CancellationToken cancellationToken = default);


    /// <summary>
    /// Starts a full lease on the row from now, just before the email goes to GOV.UK Notify.
    /// Returns false when this worker no longer holds the row: another worker took it back, or it
    /// is no longer Sending. The caller then does not send.
    /// </summary>
    Task<bool> RenewClaimAsync(ClaimedRecipient recipient, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads again, just before the row is composed and sent, what can change while a batch is
    /// sent: whether the address is suppressed, whether the person still follows the page or list,
    /// whether a summary's subscriber moved to another address, and whether the subscriber was
    /// erased. It also renews the lease, in the same statement. Returns the row with fresh
    /// <see cref="ClaimedRecipient.Suppressed"/>, <see cref="ClaimedRecipient.StillFollowing"/> and
    /// <see cref="ClaimedRecipient.AddressChanged"/> values, or null when this worker no longer
    /// holds the row or its subscriber was erased. The caller then does not send.
    /// </summary>
    Task<ClaimedRecipient?> RecheckAsync(ClaimedRecipient recipient, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that GOV.UK Notify was unavailable: a 5xx, a 429, a timeout, a network error, or a
    /// failed "does Notify already have it?" lookup. No attempt is spent. The row backs off and
    /// waits, until the time budget from its first such failure runs out; then it is parked as
    /// Failed. A non-null <paramref name="clientReference"/> is stored, so the next attempt asks
    /// Notify for the email first. Null keeps the stored one. Only a sent row clears it.
    /// </summary>
    Task<bool> MarkUnavailableAsync(
        ClaimedRecipient recipient, string error, string? clientReference, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives claimed rows back without spending an attempt: rows not yet started when the drain
    /// stops for a pause or a shutdown. A reclaimed row keeps the send id as its reference, so
    /// the attempt after it still asks GOV.UK Notify first.
    /// </summary>
    Task ReleaseAsync(IReadOnlyList<ClaimedRecipient> recipients, CancellationToken cancellationToken = default);

    /// <summary>How many emails wait to be sent: pending or sending rows of sends that are not
    /// stopped. While sending is off, these all go when it is turned on.</summary>
    Task<int> CountWaitingAsync(CancellationToken cancellationToken = default);

    /// <summary>True while the outbox is paused because GOV.UK Notify was unavailable or refused
    /// the key. Nothing is claimed while it is paused.</summary>
    Task<bool> IsPausedAsync(CancellationToken cancellationToken = default);

    /// <summary>Pauses the outbox, for both workers, for the time the reason gives.</summary>
    Task PauseAsync(OutboxPauseReason reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the Failed rows of a send back in the queue, with a fresh attempt count and time
    /// budget. Each row keeps its stored reference, so GOV.UK Notify is asked for an earlier
    /// email before anything is sent again. A stopped send is not changed.
    /// </summary>
    Task<SendRetryOutcome> RetryFailedAsync(Guid sendId, string? userId, CancellationToken cancellationToken = default);

    Task<bool> MarkSkippedAsync(
        ClaimedRecipient recipient, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the undelivered remainder of a send that has not already finished. Already-sent
    /// emails cannot be recalled, and stopping a send twice, or one that has already finished, is
    /// reported rather than treated as an error.
    /// </summary>
    Task<SendStopOutcome> CancelAsync(Guid sendId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Whether a send has been stopped. Used by the drain so a stop lets through at most
    /// the one email already being handed to Notify, not the rest of the batch.</summary>
    Task<bool> IsSendCancelledAsync(Guid sendId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recovers rows the claim will otherwise never offer again on its own: one left waiting or in
    /// flight on a send that has since been stopped or whose subscriber was erased. A row that has
    /// stopped a worker too many times is left to the claim, so the drain can ask GOV.UK Notify for
    /// it first. Returns how many rows were settled.
    /// </summary>
    Task<int> SettleAsync(CancellationToken cancellationToken = default);
}
