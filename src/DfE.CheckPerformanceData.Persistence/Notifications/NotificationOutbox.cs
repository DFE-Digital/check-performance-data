using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The durable fan-out.
//
// The existing INotificationDispatcher is an in-process Channel drained by a hosted service in the
// web app: correct for "one email when a request is submitted", and wrong here. A pod restart
// part-way through a fan-out would drop the remainder silently and leave nothing to say who had
// been reached. Rows in a table survive the restart, and the same rows are the audit.
//
// The module's one total lock order, wherever a path needs more than one of these tables at
// once: a notification_sends row first, then notification_send_recipients rows, then subscribers
// rows, each set taken FOR UPDATE ORDER BY id. This class's own send-row-then-recipient-row
// locking (see CancelAsync and MarkFailedAsync below) is the first two steps of it; the delivery
// reconciler's ApplyAsync and SuppressAddressAsync, and the sign-in reconciler's merge, both lock
// across the last two and both follow the same order, so none of these explicitly id-ordered paths
// can deadlock against another by taking the shared tables in opposite directions. A few
// multi-row scans elsewhere (CancelAsync's Pending sweep, a settle, the reconciler's expiry sweep)
// still lock in scan order rather than id order against the merge's collision pair; Postgres
// detects that (40P01) and both sides retry, so it is a rare retry rather than a hang.
public sealed class NotificationOutbox : INotificationOutbox
{
    // How long a claim holds a row before another worker may take it back. Far longer than any
    // single Notify call, so a live worker's row is never taken from under it — this is what lets
    // a dead worker's row be told apart from a slow but living one.
    internal static readonly TimeSpan SendingLease = TimeSpan.FromMinutes(10);

    // Kept and duplicate rows are merged and sorted by subscriber id, rather than added as two
    // separate groups, so the rows are tracked in the same order the enqueue locks their
    // subscribers in. The lock order itself does not rest on this: EF does not promise to emit
    // inserts in the order they were added, so the enqueue takes every subscriber row's KEY SHARE
    // lock explicitly, in id order, before anything is written (see LockSubscribersAsync).
    internal static List<(AudienceMember Member, string Status, string? SkipReason)> OrderForInsert(
        IReadOnlyList<AudienceMember> keep, IReadOnlyList<AudienceMember> duplicates) =>
        keep.Select(m => (Member: m, Status: "Pending", SkipReason: (string?)null))
            .Concat(duplicates.Select(m => (Member: m, Status: "Skipped", SkipReason: (string?)"DuplicateAddress")))
            .OrderBy(x => x.Member.SubscriberId)
            .ToList();

    private readonly IPortalDbContext _dbContext;
    private readonly TimeProvider _clock;

    public NotificationOutbox(IPortalDbContext dbContext, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<Guid?> EnqueuePageChangeAsync(
        Guid pageNodeId, string subject, Guid? templateVersionId, string? userId, string? ruleKey,
        bool recipientCeilingConfirmed = false, Guid? pageNodeVersionId = null,
        CancellationToken cancellationToken = default)
    {
        // Suppressed addresses are excluded here rather than at send time, so the recipient count
        // recorded on the send is the number of people who will actually be emailed. The check is
        // address-level (see AddressSuppression), not just this row's own flag, so a row that shares
        // a suppressed mailbox with another subscriber row is excluded too. Unconfirmed rows are
        // excluded for the same reason as suppression — nothing may email an address nobody has
        // proven. What comes back is one row per PageSubscription; two rows can still share an
        // address, which Dedupe resolves next.
        var audience = await PageChangeAudience.LoadAsync(_dbContext, pageNodeId, cancellationToken);
        var (keep, duplicates) = AudienceDedupe.Dedupe(audience);

        // Nobody to tell. Writing an empty send would put a row in the history that says an email
        // went out when none did.
        if (keep.Count == 0) return null;

        var sendId = Guid.NewGuid();
        var now = _clock.GetUtcNow().UtcDateTime;

        _dbContext.NotificationSends.Add(new NotificationSend
        {
            Id = sendId,
            Kind = "PageChanged",
            PageNodeId = pageNodeId,
            PageNodeVersionId = pageNodeVersionId,
            EmailTemplateVersionId = templateVersionId,
            RuleKey = ruleKey,
            Subject = subject,
            CreatedAtUtc = now,
            CreatedBy = userId,
            // The number of inboxes reached, not the number of rows: this is the figure the editor
            // approved, and it has to agree with the recipient ceiling and the drift check, which
            // read the same audience.
            RecipientCount = keep.Count
        });

        foreach (var (member, status, skipReason) in OrderForInsert(keep, duplicates))
        {
            _dbContext.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(),
                NotificationSendId = sendId,
                SubscriberId = member.SubscriberId,
                Status = status,
                SkipReason = skipReason,
                CreatedAtUtc = now
            });
        }

        // One explicit entry for the send itself, in the same SaveChangesAsync as the rows it
        // describes, so a failure to write it is also a failure to queue. Neither outbox entity is
        // auto-audited (see PortalDbContext.CollectAuditEntries), because a row per recipient would
        // be thousands of audit rows per send in a table with no retention purge, and this entry
        // already records who queued it and how many inboxes it reached.
        var payload = JsonSerializer.Serialize(new
        {
            sendId,
            kind = "PageChanged",
            pageNodeId,
            pageNodeVersionId,
            subject,
            emailTemplateVersionId = templateVersionId,
            ruleKey,
            recipientCount = keep.Count,
            duplicatesSkipped = duplicates.Count,
            recipientCeilingConfirmed
        });
        _dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "NotificationSend",
            EntityId = sendId.ToString(),
            Action = "Queue",
            NewValues = payload,
            Timestamp = now,
            UserId = userId
        });

        var subscriberIds = keep.Concat(duplicates).Select(m => m.SubscriberId).Distinct().ToArray();
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            await LockSubscribersAsync(subscriberIds, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
        return sendId;
    }

    // Every recipient row's INSERT takes a KEY SHARE lock on its subscriber row through the
    // foreign-key check, in whatever order EF happens to emit the inserts. Every other path that
    // locks more than one subscriber row (erasure, the sign-in merge, suppression) takes them in
    // id order, so the same locks are taken here first, explicitly and in id order, inside the
    // transaction the inserts commit in. The FK checks then find them already held, and a
    // concurrent erasure or merge on a shared address meets this path in the same order rather
    // than the opposite one.
    private async Task LockSubscribersAsync(Guid[] subscriberIds, CancellationToken cancellationToken) =>
        await _dbContext.Database
            .SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM subscribers
                WHERE id = ANY({subscriberIds})
                ORDER BY id
                FOR KEY SHARE
                """)
            .ToListAsync(cancellationToken);

    // The budget lock is a single fixed key, shared by every claim: there is one outbox, so one
    // lock is enough to serialise "how much budget is left" across both replicas. An ASCII-derived
    // constant ("NOTIOUTB"), the same convention PostgresContentStagingLock uses, chosen away from
    // other advisory-lock keys in the codebase.
    private const long OutboxClaimLockKey = 0x4E4F_5449_4F55_5442L;

    public async Task<OutboxClaim> ClaimAsync(
        int batchSize, int sendsPerMinute, CancellationToken cancellationToken = default)
    {
        if (batchSize <= 0) return new OutboxClaim([], false);
        var now = _clock.GetUtcNow().UtcDateTime;
        var leaseExpiry = now.Subtract(SendingLease);
        var windowStart = now.Subtract(TimeSpan.FromSeconds(60));

        return await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();

            // Transaction-scoped, not session-scoped: released automatically at commit, on the same
            // connection that took it. A session-scoped lock would be silently granted to whichever
            // caller next inherits this pooled, retried connection once it returns to the pool
            // between statements. The lock covers only this short transaction, not the sending that
            // follows, so both replicas still send in parallel.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({OutboxClaimLockKey})", cancellationToken);

            // Every claim stamps claimed_at_utc, including a reclaim, so "claims in the last sixty
            // seconds" is exactly "Notify attempts in the last sixty seconds" across both replicas,
            // over any trailing window rather than a fixed clock-minute bucket.
            var used = await _dbContext.NotificationSendRecipients
                .CountAsync(r => r.ClaimedAtUtc != null && r.ClaimedAtUtc > windowStart, cancellationToken);

            var budget = Math.Max(0, sendsPerMinute - used);
            var take = Math.Min(batchSize, budget);
            var budgetExhausted = budget < batchSize;

            if (take == 0) return new OutboxClaim([], budgetExhausted);

            // FOR UPDATE SKIP LOCKED, not a plain SELECT-then-UPDATE.
            //
            // Production runs two worker replicas and none of the existing retention jobs takes any
            // lock, so two drains running at once is the normal case rather than an edge case. SKIP
            // LOCKED lets each worker take a disjoint batch without either waiting on the other, and
            // the UPDATE in the same statement means a claimed row cannot be claimed again even if
            // this process dies immediately afterwards.
            //
            // Two ways into the same claimable set: an ordinary Pending row, or a row left Sending
            // by a worker that never came back — told apart from one a live worker is still holding
            // by how long ago it was last claimed. Both branches take the attempt ceiling into
            // account so a row that keeps crashing a worker on every attempt does not crash-loop
            // both replicas forever; SettleAsync is what turns that row terminal once the claim
            // stops offering it.
            //
            // A Sending row with no claimed_at_utc is not treated as expired here — SettleAsync
            // stamps it first, so it starts a full lease from that point rather than being reclaimed
            // on the very next pass. That matters for a row left Sending with no claim time (for
            // example by a worker that predates the claim timestamp): immediately reclaiming it
            // would hand it to a second worker while the first is still holding it, sending it twice.
            // A worker that dies after Notify accepted a message but before the row was marked
            // Sent leaves it Sending. Once its lease expires the claim takes it back and marks it
            // reclaimed, and the drain asks Notify for the email before it sends again.
            //
            // Cancelled sends are excluded in the same statement: a cancel must stop the remainder
            // even if a drain is already in flight.
            var claimed = await _dbContext.Database
                .SqlQuery<ClaimedRow>($"""
                    WITH claimed AS (
                        SELECT r.id, r.status = 'Sending' AS reclaimed
                        FROM notification_send_recipients r
                        JOIN notification_sends s ON s.id = r.notification_send_id
                        WHERE s.cancelled_at_utc IS NULL
                          AND r.attempts < {MaxAttempts}
                          AND r.subscriber_id IS NOT NULL
                          AND (
                            (r.status = 'Pending'
                             AND (r.next_attempt_at_utc IS NULL OR r.next_attempt_at_utc <= {now}))
                            OR
                            (r.status = 'Sending' AND r.claimed_at_utc <= {leaseExpiry})
                          )
                        ORDER BY r.created_at_utc
                        LIMIT {take}
                        FOR UPDATE OF r SKIP LOCKED
                    )
                    UPDATE notification_send_recipients r
                    SET status = 'Sending', attempts = r.attempts + 1, claimed_at_utc = {now}
                    FROM claimed c
                    JOIN notification_sends s ON s.id = (
                        SELECT notification_send_id FROM notification_send_recipients WHERE id = c.id)
                    JOIN subscribers sub ON sub.id = (
                        SELECT subscriber_id FROM notification_send_recipients WHERE id = c.id)
                    WHERE r.id = c.id
                    RETURNING
                        r.id                        AS "RecipientId",
                        r.notification_send_id      AS "SendId",
                        r.subscriber_id             AS "SubscriberId",
                        sub.email_normalised        AS "Email",
                        s.email_template_version_id AS "EmailTemplateVersionId",
                        s.page_node_id              AS "PageNodeId",
                        s.created_by                AS "SentBy",
                        r.attempts                  AS "Attempts",
                        r.unconfirmed_client_reference AS "UnconfirmedClientReference",
                        c.reclaimed                 AS "Reclaimed",
                        sub.user_sub IS NOT NULL    AS "SignedIn",
                        EXISTS (
                            SELECT 1 FROM subscribers x
                            WHERE x.email_normalised = sub.email_normalised AND x.suppressed_at_utc IS NOT NULL
                        ) AS "Suppressed",
                        (s.page_node_id IS NULL OR EXISTS (
                            SELECT 1 FROM page_subscriptions ps
                            JOIN subscribers y ON y.id = ps.subscriber_id
                            WHERE ps.page_node_id = s.page_node_id
                              AND y.email_normalised = sub.email_normalised
                              AND y.confirmed_at_utc IS NOT NULL
                        )) AS "StillFollowing"
                    """)
                .ToListAsync(cancellationToken);

            var recipients = claimed
                .Select(r => new ClaimedRecipient
                {
                    RecipientId = r.RecipientId,
                    SendId = r.SendId,
                    SubscriberId = r.SubscriberId,
                    Email = r.Email,
                    EmailTemplateVersionId = r.EmailTemplateVersionId,
                    PageNodeId = r.PageNodeId,
                    SentBy = r.SentBy,
                    Attempts = r.Attempts,
                    SignedIn = r.SignedIn,
                    Suppressed = r.Suppressed,
                    StillFollowing = r.StillFollowing,
                    UnconfirmedClientReference = r.UnconfirmedClientReference,
                    Reclaimed = r.Reclaimed
                })
                .ToList();

            return new OutboxClaim(recipients, budgetExhausted);
        }, cancellationToken);
    }

    public async Task<bool> MarkSentAsync(
        ClaimedRecipient recipient, string notifyMessageId, bool mocked, CancellationToken cancellationToken = default)
    {
        var changed = await StillClaimed(recipient)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sent")
                .SetProperty(r => r.NotifyMessageId, notifyMessageId)
                .SetProperty(r => r.SentAtUtc, _clock.GetUtcNow().UtcDateTime)
                .SetProperty(r => r.LastError, (string?)null)
                .SetProperty(r => r.UnconfirmedClientReference, (string?)null)
                .SetProperty(r => r.Mocked, mocked),
                cancellationToken) > 0;

        if (changed)
        {
            await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
            await ForgetErasedAddressAsync(recipient, cancellationToken);
        }
        return changed;
    }

    public Task<bool> MarkFailedAsync(
        ClaimedRecipient recipient, string error, bool retryable, CancellationToken cancellationToken = default) =>
        MarkFailedCoreAsync(recipient, error, retryable, unconfirmedClientReference: null, cancellationToken);

    public Task<bool> MarkFailedMaybeSentAsync(
        ClaimedRecipient recipient, string error, string clientReference, CancellationToken cancellationToken = default) =>
        MarkFailedCoreAsync(recipient, error, retryable: true, clientReference, cancellationToken);

    // A null reference keeps the one stored. Any failure after an unclear one, a 4xx included,
    // leaves the row marked: Notify may still hold the email that the unclear attempt sent.
    private async Task<bool> MarkFailedCoreAsync(
        ClaimedRecipient recipient, string error, bool retryable, string? unconfirmedClientReference,
        CancellationToken cancellationToken)
    {
        // Masked and truncated: an exception message can quote the address, and Notify's error
        // bodies can be long. The column is for diagnosis rather than for a full transcript.
        var trimmed = SendErrorText.Redact(error, 900) ?? string.Empty;

        // A 400 will fail identically however many times it is retried. Parking it as Failed is
        // what stops the job spinning on a malformed personalisation until somebody notices. A row
        // at the attempt ceiling is parked the same way. The claim set the attempt count, so it is
        // the count to compare.
        if (!retryable || recipient.Attempts >= MaxAttempts)
        {
            var parked = await StillClaimed(recipient)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Failed")
                    .SetProperty(r => r.LastError, trimmed)
                    .SetProperty(r => r.UnconfirmedClientReference,
                        r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                    cancellationToken) > 0;

            if (parked)
            {
                await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
                await ForgetErasedAddressAsync(recipient, cancellationToken);
            }
            return parked;
        }

        // Exponential back-off with the attempt count already incremented by the claim.
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, recipient.Attempts - 1)));
        var nextAttemptAtUtc = _clock.GetUtcNow().UtcDateTime.Add(delay);

        // One transaction, so a stop landing between reading the send's cancelled flag and writing
        // this row cannot leave it re-queued to Pending on a send the claim will never offer again.
        // The send row is locked first, then the recipient row — the same order CancelAsync and the
        // reconciler's technical-failure re-queue take it, so none of the three can ever interleave
        // with one holding the send lock while another writes the recipient row.
        var changed = await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();

            var cancelledAtUtc = await _dbContext.Database
                .SqlQuery<DateTime?>($"""
                    SELECT s.cancelled_at_utc AS "Value"
                    FROM notification_sends s
                    WHERE s.id = {recipient.SendId}
                    FOR UPDATE OF s
                    """)
                .SingleOrDefaultAsync(cancellationToken);

            if (cancelledAtUtc is not null)
            {
                // The send was stopped while this attempt was in flight. Nothing will ever claim
                // this row again, so putting it back to Pending would strand it waiting forever —
                // it is recorded as not sent instead, the same as every other row the stop caught.
                return await StillClaimed(recipient)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.Status, "Skipped")
                        .SetProperty(r => r.SkipReason, "SendCancelled")
                        .SetProperty(r => r.LastError, trimmed)
                        .SetProperty(r => r.UnconfirmedClientReference,
                            r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                        cancellationToken) > 0;
            }

            return await StillClaimed(recipient)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Pending")
                    .SetProperty(r => r.LastError, trimmed)
                    .SetProperty(r => r.NextAttemptAtUtc, nextAttemptAtUtc)
                    .SetProperty(r => r.UnconfirmedClientReference,
                        r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                    cancellationToken) > 0;
        }, cancellationToken);

        // A skipped row can be the last one a send was waiting on; a re-queued Pending row cannot
        // be, so this is a no-op in that branch.
        if (changed)
        {
            await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
            await ForgetErasedAddressAsync(recipient, cancellationToken);
        }
        return changed;
    }

    // Erasure leaves a row inside its lease to the worker that holds it, and clears the email log.
    // The mailer then writes a new log row with the erased address when that worker finishes, so
    // the outcome of the attempt removes it again. Called after the row is updated: that update
    // waits for an erasure holding the row lock, so the subscriber id read here is the committed
    // one. When the address has signed up again since, its log rows belong to the new subscriber
    // and stay. Compared lower-cased, as the erasure does.
    private async Task ForgetErasedAddressAsync(ClaimedRecipient recipient, CancellationToken cancellationToken)
    {
        var erased = await _dbContext.NotificationSendRecipients
            .AnyAsync(r => r.Id == recipient.RecipientId && r.SubscriberId == null, cancellationToken);
        if (!erased) return;

        var email = recipient.Email.ToLowerInvariant();
        if (await _dbContext.Subscribers.AnyAsync(s => s.EmailNormalised == email, cancellationToken)) return;

        await _dbContext.EmailLogEntries
            .Where(e => e.Recipient.ToLower() == email)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<bool> MarkSkippedAsync(
        ClaimedRecipient recipient, string reason, CancellationToken cancellationToken = default)
    {
        var changed = await StillClaimed(recipient)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Skipped")
                .SetProperty(r => r.SkipReason, reason),
                cancellationToken) > 0;

        if (changed) await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
        return changed;
    }

    // The row while this worker's claim on it holds: still Sending, with the attempt count that
    // this claim set. A reclaim after the lease expired adds one to the count, so it no longer
    // matches. See the comment on the Mark methods in INotificationOutbox.
    private IQueryable<NotificationSendRecipient> StillClaimed(ClaimedRecipient recipient) =>
        _dbContext.NotificationSendRecipients.Where(r =>
            r.Id == recipient.RecipientId && r.Status == "Sending" && r.Attempts == recipient.Attempts);

    // Stopping cannot recall what has already gone. The header is stamped first, and only when the
    // send has not already been stopped or finished, so no worker claims anything more the moment
    // this commits, and a send that has already finished cannot have its history rewritten by a
    // stray stop. Rows a worker is already holding finish on their own; the drain's own per-row
    // check (see NotificationOutboxJob) is what stops the rest of that worker's batch.
    public async Task<SendStopOutcome> CancelAsync(
        Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault,
            // and this method tracks nothing of its own, but the same discipline every other
            // retried delegate in this module follows.
            _dbContext.ChangeTracker.Clear();
            var now = _clock.GetUtcNow().UtcDateTime;

            // Stamped before the sweep, in the same transaction and on the same row order
            // ApplyAsync's own re-queue decision and MarkFailedAsync's stop check both lock: send
            // row first, recipient rows second. That order means none of the three can ever
            // interleave with one holding the send lock while another writes a recipient row —
            // whichever commits first is the one the others see.
            var stamped = await _dbContext.NotificationSends
                .Where(s => s.Id == sendId && s.CancelledAtUtc == null && s.CompletedAtUtc == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CancelledAtUtc, now)
                    .SetProperty(s => s.CancelledBy, userId),
                    cancellationToken);

            if (stamped == 0)
            {
                var header = await _dbContext.NotificationSends
                    .Where(s => s.Id == sendId)
                    .Select(s => new { s.CancelledAtUtc, s.CompletedAtUtc })
                    .SingleOrDefaultAsync(cancellationToken);

                if (header is null) return new SendStopOutcome(SendStopResult.NotFound, 0, 0, 0);

                return new SendStopOutcome(
                    header.CancelledAtUtc is not null
                        ? SendStopResult.AlreadyStopped
                        : SendStopResult.AlreadyFinished,
                    0, 0, 0);
            }

            // Only Pending rows. A row already claimed by a worker is mid-flight, and one already
            // Sent cannot be recalled — the point of cancelling is to stop the remainder. A row
            // re-queued to Pending after this statement has already run is caught by the same lock
            // the re-queue takes on the send row above, not by this sweep running twice.
            var stopped = await _dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.Status == "Pending")
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Skipped")
                    .SetProperty(r => r.SkipReason, "SendCancelled"),
                    cancellationToken);

            var inFlight = await _dbContext.NotificationSendRecipients
                .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sending", cancellationToken);
            var alreadySent = await _dbContext.NotificationSendRecipients
                .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent", cancellationToken);

            if (inFlight == 0)
            {
                await _dbContext.NotificationSends
                    .Where(s => s.Id == sendId && s.CompletedAtUtc == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.CompletedAtUtc, now), cancellationToken);
            }

            _dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "NotificationSend",
                EntityId = sendId.ToString(),
                Action = "Stop",
                NewValues = JsonSerializer.Serialize(new { stopped, inFlight, alreadySent }),
                Timestamp = now,
                UserId = userId
            });
            await _dbContext.SaveChangesAsync(cancellationToken);

            return new SendStopOutcome(SendStopResult.Stopped, stopped, inFlight, alreadySent);
        }, cancellationToken);

    public Task<bool> IsSendCancelledAsync(Guid sendId, CancellationToken cancellationToken = default) =>
        _dbContext.NotificationSends
            .Where(s => s.Id == sendId)
            .Select(s => s.CancelledAtUtc != null)
            .SingleOrDefaultAsync(cancellationToken);

    // Recovers rows the claim will never offer again on its own: one left Sending by a worker that
    // is not coming back for it, past the same lease the claim uses to tell a dead worker from a
    // slow one. Two shapes, both idempotent and safe to run from both replicas at once:
    //
    //   - it has already used every attempt the claim allows, so it is failed outright rather than
    //     left Sending for ever;
    //   - it belongs to a send that has since been stopped, so the claim excludes it permanently —
    //     nothing will ever pick it back up, and it is recorded as not sent.
    //   - its subscriber was erased, so the claim skips it; it is recorded as not sent.
    //
    // Called at the top of every drain pass, so "sending" on the history screen never means
    // "abandoned" for longer than one lease plus one pass.
    public async Task<int> SettleAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var leaseExpiry = now.Subtract(SendingLease);

        // A Sending row can reach this column-less: a row a pre-upgrade pod claimed before
        // claimed_at_utc existed, or (belt and braces) any other way a Sending row ends up with no
        // timestamp. Stamped here rather than treated as already expired, so it starts its own
        // lease from now and the two checks below never have to special-case NULL.
        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE notification_send_recipients
            SET claimed_at_utc = {now}
            WHERE status = 'Sending' AND claimed_at_utc IS NULL
            """, cancellationToken);

        var failedSendIds = await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Failed',
                    last_error = 'The worker stopped while sending this email too many times.'
                WHERE r.status = 'Sending'
                  AND r.claimed_at_utc <= {leaseExpiry}
                  AND r.attempts >= {MaxAttempts}
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        var stoppedSendIds = await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Skipped', skip_reason = 'SendCancelled'
                FROM notification_sends s
                WHERE s.id = r.notification_send_id
                  AND s.cancelled_at_utc IS NOT NULL
                  AND r.status = 'Sending'
                  AND r.claimed_at_utc <= {leaseExpiry}
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        // The bookkeeping invariant behind the stop's safety guarantee: whatever race leaves a row
        // Pending on a send that has already been stopped — a re-queue that lands in the narrow
        // window before the stop's own lock, or any future re-queue path that does the same — this
        // catches it. No new claim can ever pick the row up (the claim excludes cancelled sends
        // outright), so without this it would say "waiting" for ever.
        var strandedSendIds = await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Skipped', skip_reason = 'SendCancelled'
                FROM notification_sends s
                WHERE s.id = r.notification_send_id
                  AND s.cancelled_at_utc IS NOT NULL
                  AND r.status = 'Pending'
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        // A row whose subscriber was erased can never be claimed again. Erasure leaves a row inside
        // its lease to the worker that holds it. If that worker dies, the row stays Sending; if the
        // attempt fails and is retried, it goes back to Pending. Either way it is ended here, a
        // Sending row only once its lease has passed, so the send can complete.
        var erasedSendIds = await _dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Skipped', skip_reason = 'Erased'
                WHERE r.subscriber_id IS NULL
                  AND (r.status = 'Pending'
                       OR (r.status = 'Sending' AND r.claimed_at_utc <= {leaseExpiry}))
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        foreach (var sendId in failedSendIds.Concat(stoppedSendIds).Concat(strandedSendIds)
                     .Concat(erasedSendIds).Distinct())
        {
            await CompleteSendIfDrainedAsync(sendId, cancellationToken);
        }

        return failedSendIds.Count + stoppedSendIds.Count + strandedSendIds.Count + erasedSendIds.Count;
    }

    // Stamps the send complete once no row is left to process, so the history can distinguish
    // "still going" from "finished, some failed".
    private async Task CompleteSendIfDrainedAsync(Guid sendId, CancellationToken cancellationToken)
    {
        var outstanding = await _dbContext.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId
                          && (r.Status == "Pending" || r.Status == "Sending"), cancellationToken);

        if (outstanding > 0) return;

        await _dbContext.NotificationSends
            .Where(s => s.Id == sendId && s.CompletedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CompletedAtUtc, _clock.GetUtcNow().UtcDateTime),
                cancellationToken);
    }

    // Shape returned by the claim statement. A record rather than the DTO because EF materialises
    // SqlQuery results by column name onto a type with settable members.
    private sealed class ClaimedRow
    {
        public Guid RecipientId { get; set; }
        public Guid SendId { get; set; }
        public Guid SubscriberId { get; set; }
        public string Email { get; set; } = string.Empty;
        public Guid? EmailTemplateVersionId { get; set; }
        public Guid? PageNodeId { get; set; }
        public string? SentBy { get; set; }
        public int Attempts { get; set; }
        public bool SignedIn { get; set; }
        public bool Suppressed { get; set; }
        public bool StillFollowing { get; set; }
        public string? UnconfirmedClientReference { get; set; }
        public bool Reclaimed { get; set; }
    }

    // Shared with the reconciler's technical-failure re-queue, which needs the same ceiling to
    // decide when a re-send attempt should stop and write a terminal status instead.
    internal const int MaxAttempts = 5;
}
