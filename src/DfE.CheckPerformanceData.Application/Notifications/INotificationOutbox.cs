namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One claimed recipient, with everything needed to send without another query.</summary>
public sealed record ClaimedRecipient
{
    public required Guid RecipientId { get; init; }
    public required Guid SendId { get; init; }
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }

    /// <summary>The template version to render, so a reword mid-send cannot change the words.</summary>
    public Guid? EmailTemplateVersionId { get; init; }

    public Guid? PageNodeId { get; init; }

    /// <summary>The mailing list of a list send, or null for any other kind.</summary>
    public Guid? MailingListId { get; init; }

    /// <summary>The kind of the send, which picks the code that builds the email.</summary>
    public required string Kind { get; init; }

    /// <summary>Who started the send, so the email log can say who it was sent by.</summary>
    public string? SentBy { get; init; }

    public required int Attempts { get; init; }

    /// <summary>
    /// The value this claim wrote on the row. Every later write for the row checks it, so a
    /// worker that lost the row to another claim changes nothing.
    /// </summary>
    public Guid ClaimToken { get; init; }

    /// <summary>
    /// True when the subscriber has a DfE Sign-in account. A follower with none gets a link to a
    /// preferences page of their own in place of the signed-in settings page.
    /// </summary>
    public bool SignedIn { get; init; } = true;

    /// <summary>
    /// Whether the subscriber is suppressed as of the claim, not as of the enqueue. A bounce
    /// recorded against an earlier send can land in the gap between the two.
    /// </summary>
    public bool Suppressed { get; init; }

    /// <summary>
    /// Whether the address still follows the page, or still belongs to the mailing list of a list
    /// send, as of the claim. A person can leave after the rows of a send are written. Any confirmed subscriber row for the address
    /// counts, because the audience is built per address.
    /// </summary>
    public bool StillFollowing { get; init; } = true;

    /// <summary>
    /// The client reference of an earlier attempt that GOV.UK Notify gave no clear answer to: a
    /// timeout, a network error or a 5xx. Notify may have sent that email. While this is set, the
    /// drain asks Notify for it before it sends again.
    /// </summary>
    public string? UnconfirmedClientReference { get; init; }

    /// <summary>
    /// True when the claim took the row back from a worker whose lease expired. That worker may
    /// have given the email to GOV.UK Notify before it stopped, so the drain asks Notify first.
    /// </summary>
    public bool Reclaimed { get; init; }

    /// <summary>
    /// When the first attempt that did not get through happened, or null. The time budget for
    /// retries starts here.
    /// </summary>
    public DateTime? FirstFailedAtUtc { get; init; }

    /// <summary>
    /// True when this claim takes the row past the attempt ceiling: workers stopped or failed on
    /// it too many times. The drain asks GOV.UK Notify for the email and never sends it again.
    /// </summary>
    public bool AtCeiling { get; init; }

    /// <summary>
    /// True when the time budget for retries ran out before this claim. An earlier attempt may
    /// have gone, so the drain asks GOV.UK Notify for the email and never sends it again.
    /// </summary>
    public bool TimeBudgetSpent { get; init; }
}

/// <summary>
/// What one claim attempt returned: the rows it took, and whether the send-rate budget was the
/// reason it could not take as many as it asked for.
/// </summary>
public sealed record OutboxClaim(IReadOnlyList<ClaimedRecipient> Recipients, bool BudgetExhausted);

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

/// <summary>Why the outbox pauses. Each reason has its own length.</summary>
public enum OutboxPauseReason
{
    /// <summary>GOV.UK Notify gave several service-wide failures in a row.</summary>
    NotifyUnavailable,

    /// <summary>GOV.UK Notify refused the API key.</summary>
    KeyRejected
}

/// <summary>What happened when a retry of a send's failed emails was attempted.</summary>
public enum SendRetryResult
{
    Retried,
    NothingToRetry,
    Stopped,
    NotFound
}

/// <summary>The outcome of a retry. <paramref name="Retried"/> is the number of rows put back in
/// the queue.</summary>
public sealed record SendRetryOutcome(SendRetryResult Result, int Retried);

/// <summary>What happened when a stop was attempted.</summary>
public enum SendStopResult
{
    Stopped,
    AlreadyStopped,
    AlreadyFinished,
    NotFound
}

/// <summary>
/// The outcome of a stop attempt. <paramref name="Stopped"/>, <paramref name="InFlight"/> and
/// <paramref name="AlreadySent"/> are only meaningful when <paramref name="Result"/> is
/// <see cref="SendStopResult.Stopped"/> — every other result changed nothing.
/// </summary>
public sealed record SendStopOutcome(SendStopResult Result, int Stopped, int InFlight, int AlreadySent);
