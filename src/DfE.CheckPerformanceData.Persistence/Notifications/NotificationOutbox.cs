using System.Runtime.CompilerServices;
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
// can deadlock against another by taking the shared tables in opposite directions.
//
// Some multi-row statements lock in scan order, not id order, so they can deadlock with the
// sign-in merge's collision pair. PostgreSQL ends one side with 40P01 (deadlock detected). Npgsql
// marks 40P01 as transient, and EnableRetryOnFailure runs that side again. The paths, and what
// runs again:
//   - CancelAsync's Pending sweep: the whole stop, in ExecuteInTransactionAsync.
//   - SettleAsync's updates and delete: each statement runs alone under the execution strategy.
//     If the retries run out, NotificationOutboxJob logs the error and the next pass settles.
//   - DeliveryStatusReconciler's expiry sweep: each statement runs alone under the strategy.
//     If the retries run out, the send is due again on a later pass.
//   - SubscriberReconciler.ReconcileAsync (the sign-in merge): the whole merge, in
//     ExecuteInTransactionAsync. If the retries run out, the sign-in still succeeds and the next
//     sign-in merges.
//   - SubscriberErasureService.EraseAsync: the whole erasure, in ExecuteInTransactionAsync.
// A stop or an erasure whose retries run out shows the error page, and the admin tries again.
// NotificationDeadlockRetryTests forces a 40P01 on each path and runs a stop, settles and merges
// at the same time.
public sealed class NotificationOutbox(IPortalDbContext dbContext, TimeProvider? clock = null) : INotificationOutbox
{
    // How long a claim holds a row before another worker may take it back. Far longer than any
    // single Notify call, so a live worker's row is never taken from under it — this is what lets
    // a dead worker's row be told apart from a slow but living one.
    internal static readonly TimeSpan SendingLease = TimeSpan.FromMinutes(10);

    // How long a row may wait for GOV.UK Notify to come back, from its first attempt that did not
    // get through. Long enough for an outage or a daily limit that lasts until midnight. Shorter
    // than the seven days Notify keeps an email, so a "not found" from Notify is still true when
    // a row resumes.
    internal static readonly TimeSpan TimeBudget = TimeSpan.FromHours(72);

    // How long Notify keeps an email. A "not found" for an attempt older than this proves nothing.
    internal static readonly TimeSpan NotifyRetention = TimeSpan.FromDays(7);

    // How long a row waits after Notify was unavailable: as long as it has already waited since
    // its first failure, so the wait doubles, from one minute up to this cap.
    internal static readonly TimeSpan MaxUnavailableBackOff = TimeSpan.FromMinutes(30);

    // How long the whole outbox waits after a service-wide failure. A refused key waits longer:
    // only somebody changing the key can fix it, so a probe every few minutes is enough.
    internal static TimeSpan PauseFor(OutboxPauseReason reason) => reason switch
    {
        OutboxPauseReason.KeyRejected => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromMinutes(5)
    };

    // Kept and duplicate rows are merged and sorted by subscriber id, rather than added as two
    // separate groups, so the rows are tracked in the same order the enqueue locks their
    // subscribers in. The lock order itself does not rest on this: EF does not promise to emit
    // inserts in the order they were added, so the enqueue takes every subscriber row's KEY SHARE
    // lock explicitly, in id order, before anything is written (see LockSubscribersAsync).
    internal static List<(AudienceMember Member, string Status, string? SkipReason)> OrderForInsert(
        IReadOnlyList<AudienceMember> keep, IReadOnlyList<AudienceMember> duplicates) =>
        keep.Select(m => m.IsHeldForDigest
                ? (Member: m, Status: "Skipped", SkipReason: (string?)NotificationRecipientStates.HeldForDigest)
                : (Member: m, Status: "Pending", SkipReason: (string?)null))
            .Concat(duplicates.Select(m => (Member: m, Status: "Skipped", SkipReason: (string?)"DuplicateAddress")))
            .OrderBy(x => x.Member.SubscriberId)
            .ToList();

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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
        var audience = await PageChangeAudience.LoadAsync(dbContext, pageNodeId, cancellationToken);

        // Nobody to tell. Writing an empty send would put a row in the history that says an email
        // went out when none did.
        if (AudienceDedupe.Dedupe(audience).Keep.Count == 0) return null;

        var sendId = Guid.NewGuid();
        var now = _clock.GetUtcNow().UtcDateTime;

        var allSubscriberIds = audience.Select(m => m.SubscriberId).Distinct().ToArray();
        int queuedRecipients = 0;
        QueuedSendRows? staged = null;
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // The audience was read without a lock. A subscriber erased or merged away since then
            // is dropped here, and the people left are counted again, so the insert cannot fail on
            // the foreign key and the publish does not roll back. The caller's drift check then
            // decides whether the smaller audience still matches what the editor approved.
            if (BeforeSubscriberLock is not null) await BeforeSubscriberLock();
            var locked = await LockSubscribersAsync(allSubscriberIds, cancellationToken);
            var (keep, duplicates) = AudienceDedupe.Dedupe(audience.Where(m => locked.Contains(m.SubscriberId)));
            if (keep.Count == 0)
            {
                queuedRecipients = 0;
                return;
            }

            var send = new NotificationSend
            {
                Id = sendId,
                Kind = NotificationSendKinds.PageChanged,
                PageNodeId = pageNodeId,
                PageNodeVersionId = pageNodeVersionId,
                EmailTemplateVersionId = templateVersionId,
                RuleKey = ruleKey,
                Subject = NotificationSubject.Fit(subject),
                CreatedAtUtc = now,
                CreatedBy = userId,
                // The number of inboxes reached, not the number of rows: this is the figure the editor
                // approved, and it has to agree with the recipient ceiling and the drift check, which
                // read the same audience.
                RecipientCount = keep.Count
            };

            // One explicit entry for the send itself, in the same SaveChangesAsync as the rows it
            // describes, so a failure to write it is also a failure to queue. Neither outbox entity is
            // auto-audited (see PortalDbContext.CollectAuditEntries), because a row per recipient would
            // be thousands of audit rows per send in a table with no retention purge, and this entry
            // already records who queued it and how many inboxes it reached.
            var rows = QueuedSendRows.Create(
                send,
                OrderForInsert(keep, duplicates)
                    .Select(x => new QueuedRecipient(x.Member.SubscriberId, x.Status, x.SkipReason)),
                new
                {
                    sendId,
                    kind = NotificationSendKinds.PageChanged,
                    pageNodeId,
                    pageNodeVersionId,
                    subject,
                    emailTemplateVersionId = templateVersionId,
                    ruleKey,
                    recipientCount = keep.Count,
                    duplicatesSkipped = duplicates.Count,
                    recipientCeilingConfirmed
                });

            // A second attempt of this transaction builds its rows again from a fresh lock.
            if (staged is not null) DetachSendRows(staged);
            staged = rows;
            queuedRecipients = keep.Count;

            var heldFollowIds = keep.Where(m => m.IsHeldForDigest).Select(m => m.PageSubscriptionId).ToArray();
            StageSendRows(rows);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (heldFollowIds.Length > 0) await AddDigestItemsAsync(sendId, heldFollowIds, now, cancellationToken);
        }, cancellationToken);
        return queuedRecipients == 0 ? null : sendId;
    }

    // Adds the send, its rows and its audit entry for one attempt of the transaction. A transient
    // fault after the save (for example on the digest item insert) makes the execution strategy
    // run the attempt again. The rollback removed the rows, but the change tracker already marks
    // them saved, so each attempt detaches them and adds them again. Only these rows are touched:
    // a caller's own tracked changes stay as they are.
    private void StageSendRows(QueuedSendRows rows)
    {
        DetachSendRows(rows);

        // The audit id comes from the database, so an id from a rolled-back attempt is not reused.
        rows.Audit.Id = 0;
        rows.AddTo(dbContext);
    }

    private void DetachSendRows(QueuedSendRows rows)
    {
        var entities = new HashSet<object>(ReferenceEqualityComparer.Instance) { rows.Send, rows.Audit };
        entities.UnionWith(rows.Recipients);
        foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => entities.Contains(e.Entity)).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    // One item per held person, in the same transaction as the send. Each item hangs off the
    // person's follow of this page, so ending the follow in any way also ends the item. The items
    // are written from the follows that still exist: a person who unfollows after the audience was
    // read gets no item, and the publish does not fail on the foreign key. The follows are locked
    // first, so an unfollow that is mid-flight either commits before (no item) or waits for this.
    private async Task AddDigestItemsAsync(
        Guid sendId, Guid[] followIds, DateTime now, CancellationToken cancellationToken)
    {
        var itemIds = followIds.Select(_ => Guid.NewGuid()).ToArray();
        await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            WITH follows AS (
                SELECT id FROM page_subscriptions
                WHERE id = ANY({followIds})
                ORDER BY id
                FOR KEY SHARE)
            INSERT INTO notification_digest_items (id, notification_send_id, page_subscription_id, created_at_utc)
            SELECT u.item_id, {sendId}, u.follow_id, {now}
            FROM unnest({itemIds}, {followIds}) AS u(item_id, follow_id)
            JOIN follows f ON f.id = u.follow_id
            """, cancellationToken);
    }

    // Every recipient row's INSERT takes a KEY SHARE lock on its subscriber row through the
    // foreign-key check, in whatever order EF happens to emit the inserts. Every other path that
    // locks more than one subscriber row (erasure, the sign-in merge, suppression) takes them in
    // id order, so the same locks are taken here first, explicitly and in id order, inside the
    // transaction the inserts commit in. The FK checks then find them already held, and a
    // concurrent erasure or merge on a shared address meets this path in the same order rather
    // than the opposite one.
    // Returns the ids that still exist: a subscriber erased or merged away is not among them.
    private async Task<HashSet<Guid>> LockSubscribersAsync(Guid[] subscriberIds, CancellationToken cancellationToken) =>
        (await dbContext.Database
            .SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM subscribers
                WHERE id = ANY({subscriberIds})
                ORDER BY id
                FOR KEY SHARE
                """)
            .ToListAsync(cancellationToken)).ToHashSet();

    /// <summary>Runs inside the enqueue transaction, before the subscribers are locked. Tests use it
    /// to erase a follower at that moment.</summary>
    internal Func<Task>? BeforeSubscriberLock { get; init; }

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
        var budgetStart = now.Subtract(TimeBudget);
        var retentionStart = now.Subtract(NotifyRetention);

        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();

            // The lease and the rate window use the database clock, not this pod's: two replicas
            // whose clocks differ must still agree when a claim has expired and how many sends
            // went in the last minute.
            var claimedAt = await DatabaseNowAsync(cancellationToken);
            var leaseExpiry = claimedAt.Subtract(SendingLease);
            var windowStart = claimedAt.Subtract(TimeSpan.FromSeconds(60));

            // Transaction-scoped, not session-scoped: released automatically at commit, on the same
            // connection that took it. A session-scoped lock would be silently granted to whichever
            // caller next inherits this pooled, retried connection once it returns to the pool
            // between statements. The lock covers only this short transaction, not the sending that
            // follows, so both replicas still send in parallel.
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({OutboxClaimLockKey})", cancellationToken);

            // The budget is the limit less the rows that can reach Notify in this minute, across
            // both replicas, over a trailing window rather than a fixed clock-minute bucket:
            //   - a row whose claimed_at_utc falls in the last sixty seconds. The claim stamps it,
            //     and RecheckAsync and RenewClaimAsync stamp it again just before the hand-off, so
            //     a row sent in the window carries a stamp from the window;
            //   - a row still Sending inside its lease, whatever its stamp: a live worker may hand
            //     it to Notify at any moment. A row past its lease is reclaimed, and stamped, before
            //     anything sends it.
            // A row handed back by ReleaseAsync keeps its stamp, so the count can be higher than
            // the real hand-offs. It can be lower only for a row stamped just before the window
            // and handed to Notify just after its start: the time between the last stamp and the
            // call to Notify is the time to render one email. So the hand-offs in any 60 seconds
            // can pass the limit only by the rows that straddle the window edge in that way.
            var used = await dbContext.NotificationSendRecipients
                .CountAsync(r => r.ClaimedAtUtc != null
                    && (r.ClaimedAtUtc > windowStart || (r.Status == "Sending" && r.ClaimedAtUtc > leaseExpiry)),
                    cancellationToken);

            var budget = Math.Max(0, sendsPerMinute - used);
            var take = Math.Min(batchSize, budget);

            // The budget held the batch back only when nothing is left of it, or when the claim
            // took all that it allowed and that was less than a batch. An empty outbox is not
            // throttled, even when the limit is below the batch size.
            if (take == 0) return new OutboxClaim([], true);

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
            // by how long ago it was last claimed. Neither branch stops at the attempt ceiling. A
            // claim that takes a row past it reports AtCeiling, and the drain then asks Notify for
            // the email and never sends it again, so a row that keeps crashing a worker cannot
            // crash-loop both replicas. A reclaimed row records the dead worker's claim time as
            // its first failure: that attempt may have gone, and the time budget starts there.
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
            // even if a drain is already in flight. Two kinds of row on a stopped send are still
            // offered, because Notify may already have their email: a dead worker's Sending row,
            // and a row that holds a reference from an attempt with no clear answer. The drain only
            // asks Notify for them. It never sends them.
            //
            // Both branches of the OR read one partial index on Pending and Sending rows, kept in
            // created_at_utc order. The claim reads the oldest rows and stops at the LIMIT. It never
            // reads finished rows, and it does not sort the whole backlog inside its lock.
            // One statement, not a UNION ALL: FOR UPDATE cannot lock the rows of a UNION, and two
            // locking sub-selects would each need their own LIMIT and lose the shared ORDER BY.
            var claimed = await dbContext.Database
                .SqlQuery<ClaimedRow>(WithSendTimeChecks($"""
                    WITH claimed AS (
                        SELECT r.id, r.status = 'Sending' AS reclaimed
                        FROM notification_send_recipients r
                        JOIN notification_sends s ON s.id = r.notification_send_id
                        WHERE r.subscriber_id IS NOT NULL
                          AND (
                            (r.status = 'Pending'
                             AND (s.cancelled_at_utc IS NULL OR r.unconfirmed_client_reference IS NOT NULL)
                             AND (r.next_attempt_at_utc IS NULL OR r.next_attempt_at_utc <= {now}))
                            OR
                            (r.status = 'Sending' AND r.claimed_at_utc <= {leaseExpiry})
                          )
                        ORDER BY r.created_at_utc
                        LIMIT {take}
                        FOR UPDATE OF r SKIP LOCKED
                    )
                    UPDATE notification_send_recipients r
                    SET status = 'Sending', attempts = r.attempts + 1, claimed_at_utc = {claimedAt},
                        claim_token = gen_random_uuid(),
                        -- The address this attempt goes to. An attempt that may find an earlier
                        -- one at Notify (a reclaim, a stored reference, the attempt ceiling) keeps
                        -- the earlier address, so the lookup asks about the right email, and so
                        -- does a summary, which was gathered for that address. Any other attempt
                        -- goes to the subscriber's address now. A summary whose subscriber has
                        -- moved to another address comes back as AddressChanged and is not sent.
                        sent_to_email = CASE
                            WHEN c.reclaimed OR r.unconfirmed_client_reference IS NOT NULL
                                 OR r.attempts + 1 > {MaxAttempts}
                                 OR s.kind IN ({NotificationSendKinds.DailyDigest}, {NotificationSendKinds.WeeklyDigest})
                            THEN COALESCE(r.sent_to_email, sub.email_normalised)
                            ELSE sub.email_normalised END,
                        first_failed_at_utc = CASE WHEN c.reclaimed
                            THEN COALESCE(r.first_failed_at_utc, r.claimed_at_utc)
                            ELSE r.first_failed_at_utc END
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
                        r.sent_to_email             AS "Email",
                        s.email_template_version_id AS "EmailTemplateVersionId",
                        s.page_node_id              AS "PageNodeId",
                        s.mailing_list_id           AS "MailingListId",
                        s.kind                      AS "Kind",
                        s.created_by                AS "SentBy",
                        r.attempts                  AS "Attempts",
                        r.claim_token               AS "ClaimToken",
                        r.unconfirmed_client_reference AS "UnconfirmedClientReference",
                        c.reclaimed                 AS "Reclaimed",
                        r.first_failed_at_utc       AS "FirstFailedAtUtc",
                        r.attempts > {MaxAttempts}  AS "AtCeiling",
                        COALESCE(r.first_failed_at_utc <= {budgetStart}, FALSE) AS "TimeBudgetSpent",
                        COALESCE(r.first_failed_at_utc <= {retentionStart}, FALSE) AS "PastNotifyRetention",
                        sub.user_sub IS NOT NULL    AS "SignedIn",
                    """))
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
                    MailingListId = r.MailingListId,
                    Kind = r.Kind,
                    SentBy = r.SentBy,
                    Attempts = r.Attempts,
                    ClaimToken = r.ClaimToken,
                    SignedIn = r.SignedIn,
                    Suppressed = r.Suppressed,
                    StillFollowing = r.StillFollowing,
                    AddressChanged = r.AddressChanged,
                    UnconfirmedClientReference = r.UnconfirmedClientReference,
                    Reclaimed = r.Reclaimed,
                    FirstFailedAtUtc = r.FirstFailedAtUtc,
                    AtCeiling = r.AtCeiling,
                    TimeBudgetSpent = r.TimeBudgetSpent,
                    PastNotifyRetention = r.PastNotifyRetention
                })
                .ToList();

            return new OutboxClaim(recipients, take < batchSize && recipients.Count == take);
        }, cancellationToken);
    }

    public async Task<bool> MarkSentAsync(
        ClaimedRecipient recipient, string notifyMessageId, bool mocked, CancellationToken cancellationToken = default)
    {
        // One transaction with the forget statements: a worker that dies between them would leave
        // a finished row that still holds an erased address and its email log row.
        var changed = await dbContext.ExecuteInTransactionAsync(async () =>
        {
            var updated = await StillClaimed(recipient)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Sent")
                    // A missing id is stored as null, never as an empty string.
                    .SetProperty(r => r.NotifyMessageId, string.IsNullOrEmpty(notifyMessageId) ? null : notifyMessageId)
                    .SetProperty(r => r.SentAtUtc, _clock.GetUtcNow().UtcDateTime)
                    .SetProperty(r => r.LastError, (string?)null)
                    .SetProperty(r => r.UnconfirmedClientReference, (string?)null)
                    // The run of failed attempts ended well, so the time budget starts again if this
                    // row is re-queued later.
                    .SetProperty(r => r.FirstFailedAtUtc, (DateTime?)null)
                    .SetProperty(r => r.Mocked, mocked),
                    cancellationToken) > 0;
            if (updated) await ForgetErasedRecipientAsync(recipient, cancellationToken);
            return updated;
        }, cancellationToken);

        if (changed) await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
        return changed;
    }

    // The claim stamps one time for the whole batch, and a batch can take a while. Renewing each
    // row just before its send means the lease covers that send, not the batch, so another worker
    // cannot take the row back while this one hands it to Notify.
    public async Task<bool> RenewClaimAsync(ClaimedRecipient recipient, CancellationToken cancellationToken = default)
    {
        var now = await DatabaseNowAsync(cancellationToken);
        return await StillClaimed(recipient)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ClaimedAtUtc, now), cancellationToken) > 0;
    }

    // The claim reads the suppression, following and address state once for the whole batch, and
    // a batch can take minutes. An unsubscribe, a bounce, an admin suppression or a move to another
    // address in that time is read here, just before the row is sent. The predicates are the
    // claim's own (SendTimeChecks). A row whose subscriber was erased has no subscriber to join,
    // so no row comes back, as for a lost claim.
    public async Task<ClaimedRecipient?> RecheckAsync(
        ClaimedRecipient recipient, CancellationToken cancellationToken = default)
    {
        var fresh = await dbContext.Database
            .SqlQuery<RecheckedRow>(WithSendTimeChecks($"""
                UPDATE notification_send_recipients r
                SET claimed_at_utc = now()
                FROM notification_sends s, subscribers sub
                WHERE r.id = {recipient.RecipientId}
                  AND r.status = 'Sending'
                  AND r.claim_token = {recipient.ClaimToken}
                  AND s.id = r.notification_send_id
                  AND sub.id = r.subscriber_id
                RETURNING
                """))
            .ToListAsync(cancellationToken);

        return fresh.Count == 0
            ? null
            : recipient with
            {
                Suppressed = fresh[0].Suppressed,
                StillFollowing = fresh[0].StillFollowing,
                AddressChanged = fresh[0].AddressChanged
            };
    }

    public Task<bool> MarkFailedAsync(
        ClaimedRecipient recipient, string error, bool retryable, string? clientReference = null,
        CancellationToken cancellationToken = default) =>
        MarkFailedCoreAsync(recipient, error, retryable, clientReference, cancellationToken);

    // GOV.UK Notify was unavailable. That says nothing about this row, so the attempt the claim
    // took is given back, and the time budget, not the attempt ceiling, decides when to stop.
    public async Task<bool> MarkUnavailableAsync(
        ClaimedRecipient recipient, string error, string? clientReference, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var firstFailedAtUtc = recipient.FirstFailedAtUtc ?? now;
        var waited = now - firstFailedAtUtc;

        if (waited >= TimeBudget)
        {
            return await ParkAsync(recipient,
                $"GOV.UK Notify was unavailable for {TimeBudget.TotalHours:0} hours. Last error: {error}",
                clientReference, cancellationToken);
        }

        var delay = TimeSpan.FromTicks(Math.Clamp(
            waited.Ticks, TimeSpan.FromMinutes(1).Ticks, MaxUnavailableBackOff.Ticks));
        return await RequeueAsync(recipient, Trim(error), clientReference, now.Add(delay),
            giveAttemptBack: true, firstFailedAtUtc, cancellationToken);
    }

    // Rows this worker claimed but did not start. One statement per row, because each row has
    // its own claim; a batch holds at most a few dozen. A reclaimed row keeps the send id as its
    // reference: the dead worker may have sent it, so the next attempt must ask Notify first.
    public async Task ReleaseAsync(IReadOnlyList<ClaimedRecipient> recipients, CancellationToken cancellationToken = default)
    {
        foreach (var recipient in recipients)
        {
            var reference = recipient.UnconfirmedClientReference
                ?? (recipient.Reclaimed ? recipient.SendId.ToString() : null);
            await StillClaimed(recipient)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Pending")
                    .SetProperty(r => r.Attempts, r => r.Attempts - 1)
                    .SetProperty(r => r.UnconfirmedClientReference, r => reference ?? r.UnconfirmedClientReference),
                    cancellationToken);
        }
    }

    // The pause lives on the one Notify settings row, so both workers see it. It is written with
    // a plain UPDATE: it does not touch the row's concurrency version, so an admin saving the
    // settings at the same time is not refused, and it is not an admin change, so it is not
    // audited. A pause only ever moves later, so a short pause cannot cut a long one short.
    public Task<int> CountWaitingAsync(CancellationToken cancellationToken = default) =>
        OutboxBacklog.Waiting(dbContext.NotificationSendRecipients).CountAsync(cancellationToken);

    public Task<bool> IsPausedAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        return dbContext.NotifyServiceSettings
            .AnyAsync(x => x.OutboxPausedUntilUtc != null && x.OutboxPausedUntilUtc > now, cancellationToken);
    }

    public async Task PauseAsync(OutboxPauseReason reason, CancellationToken cancellationToken = default)
    {
        var until = _clock.GetUtcNow().UtcDateTime.Add(PauseFor(reason));
        await dbContext.NotifyServiceSettings
            .Where(x => x.OutboxPausedUntilUtc == null || x.OutboxPausedUntilUtc < until)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.OutboxPausedUntilUtc, until), cancellationToken);
    }

    // The send row is locked first, then its recipient rows: the module's lock order, the same
    // as CancelAsync, so a stop and a retry cannot cross. A stopped send stays stopped.
    public async Task<SendRetryOutcome> RetryFailedAsync(
        Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            var now = _clock.GetUtcNow().UtcDateTime;

            var header = await dbContext.Database
                .SqlQuery<DateTime?>($"""
                    SELECT s.cancelled_at_utc AS "Value"
                    FROM notification_sends s
                    WHERE s.id = {sendId}
                    FOR UPDATE OF s
                    """)
                .ToListAsync(cancellationToken);

            if (header.Count == 0) return new SendRetryOutcome(SendRetryResult.NotFound, 0);
            if (header[0] is not null) return new SendRetryOutcome(SendRetryResult.Stopped, 0);

            // A fresh attempt count and time budget. The stored reference stays, so the drain asks
            // Notify for an earlier email before it sends again. An erased subscriber's row has no
            // address, so it stays as it is.
            var retried = await dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.Status == "Failed" && r.SubscriberId != null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Pending")
                    .SetProperty(r => r.Attempts, 0)
                    .SetProperty(r => r.NextAttemptAtUtc, (DateTime?)null)
                    .SetProperty(r => r.FirstFailedAtUtc, (DateTime?)null),
                    cancellationToken);

            if (retried == 0) return new SendRetryOutcome(SendRetryResult.NothingToRetry, 0);

            // The delivery reconciler may have finished with the send. Cleared, so it polls the
            // retried emails too and records their bounces.
            await dbContext.NotificationSends
                .Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CompletedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.DeliveryReconciledAtUtc, (DateTime?)null)
                    .SetProperty(s => s.DeliveryNextCheckAtUtc, (DateTime?)null), cancellationToken);

            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "NotificationSend",
                EntityId = sendId.ToString(),
                Action = "RetryFailed",
                NewValues = JsonSerializer.Serialize(new { retried }),
                Timestamp = now,
                UserId = userId
            });
            await dbContext.SaveChangesAsync(cancellationToken);

            return new SendRetryOutcome(SendRetryResult.Retried, retried);
        }, cancellationToken);

    // A null reference keeps the one stored. Any failure after an unclear one, a 4xx included,
    // leaves the row marked: Notify may still hold the email that the unclear attempt sent.
    private async Task<bool> MarkFailedCoreAsync(
        ClaimedRecipient recipient, string error, bool retryable, string? unconfirmedClientReference,
        CancellationToken cancellationToken)
    {
        // A 400 will fail identically however many times it is retried. Parking it as Failed is
        // what stops the job spinning on a malformed personalisation until somebody notices. A
        // retryable failure is not parked at the attempt ceiling here: the next claim reports the
        // ceiling, and the drain asks Notify for the email before the row is failed.
        if (!retryable) return await ParkAsync(recipient, error, unconfirmedClientReference, cancellationToken);

        // Exponential back-off with the attempt count already incremented by the claim. This
        // failure spends the attempt.
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, recipient.Attempts - 1)));
        var nextAttemptAtUtc = _clock.GetUtcNow().UtcDateTime.Add(delay);
        return await RequeueAsync(recipient, Trim(error), unconfirmedClientReference, nextAttemptAtUtc,
            giveAttemptBack: false, recipient.FirstFailedAtUtc, cancellationToken);
    }

    // Masked and truncated: an exception message can quote the address, and Notify's error
    // bodies can be long. The column is for diagnosis rather than for a full transcript.
    private static string Trim(string error) => SendErrorText.Redact(error, 900) ?? string.Empty;

    private async Task<bool> ParkAsync(
        ClaimedRecipient recipient, string error, string? unconfirmedClientReference, CancellationToken cancellationToken)
    {
        var trimmed = Trim(error);
        // One transaction with the forget statements, as in MarkSentAsync.
        var parked = await dbContext.ExecuteInTransactionAsync(async () =>
        {
            var updated = await StillClaimed(recipient)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Failed")
                    .SetProperty(r => r.LastError, trimmed)
                    .SetProperty(r => r.UnconfirmedClientReference,
                        r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                    cancellationToken) > 0;
            if (updated) await ForgetErasedRecipientAsync(recipient, cancellationToken);
            return updated;
        }, cancellationToken);

        if (parked) await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
        return parked;
    }

    private async Task<bool> RequeueAsync(
        ClaimedRecipient recipient, string trimmed, string? unconfirmedClientReference, DateTime nextAttemptAtUtc,
        bool giveAttemptBack, DateTime? firstFailedAtUtc, CancellationToken cancellationToken)
    {
        var attemptsBack = giveAttemptBack ? 1 : 0;

        // One transaction, so a stop landing between reading the send's cancelled flag and writing
        // this row cannot leave it re-queued to Pending on a send the claim will never offer again.
        // The send row is locked first, then the recipient row — the same order CancelAsync and the
        // reconciler's technical-failure re-queue take it, so none of the three can ever interleave
        // with one holding the send lock while another writes the recipient row.
        var changed = await dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();

            var cancelledAtUtc = await dbContext.Database
                .SqlQuery<DateTime?>($"""
                    SELECT s.cancelled_at_utc AS "Value"
                    FROM notification_sends s
                    WHERE s.id = {recipient.SendId}
                    FOR UPDATE OF s
                    """)
                .SingleOrDefaultAsync(cancellationToken);

            // The send was stopped while this attempt was in flight. A row with no reference
            // certainly did not go, and nothing will claim it again, so it is recorded as not sent,
            // the same as every other row the stop caught. A row with a reference may have gone:
            // it goes back to Pending, and the claim offers it again so the drain asks Notify.
            bool updated;
            if (cancelledAtUtc is not null
                && (unconfirmedClientReference ?? recipient.UnconfirmedClientReference) is null)
            {
                updated = await StillClaimed(recipient)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.Status, "Skipped")
                        .SetProperty(r => r.SkipReason, "SendCancelled")
                        .SetProperty(r => r.LastError, trimmed)
                        .SetProperty(r => r.UnconfirmedClientReference,
                            r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                        cancellationToken) > 0;
            }
            else
            {
                updated = await StillClaimed(recipient)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.Status, "Pending")
                        .SetProperty(r => r.Attempts, r => r.Attempts - attemptsBack)
                        .SetProperty(r => r.LastError, trimmed)
                        .SetProperty(r => r.NextAttemptAtUtc, nextAttemptAtUtc)
                        .SetProperty(r => r.FirstFailedAtUtc, firstFailedAtUtc)
                        .SetProperty(r => r.UnconfirmedClientReference,
                            r => unconfirmedClientReference ?? r.UnconfirmedClientReference),
                        cancellationToken) > 0;
            }

            // In the same transaction as the update, as in ParkAsync and MarkSentAsync, so a
            // finished row never commits with an erased address still on it.
            if (updated) await ForgetErasedRecipientAsync(recipient, cancellationToken);
            return updated;
        }, cancellationToken);

        // A skipped row can be the last one a send was waiting on; a re-queued Pending row cannot
        // be, so this is a no-op in that branch.
        if (changed) await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
        return changed;
    }

    // Erasure leaves a row inside its lease to the worker that holds it, and clears the email log.
    // The mailer then writes a new log row with the erased address when that worker finishes, so
    // the outcome of the attempt removes it again. Called after the row is updated: that update
    // waits for an erasure holding the row lock, so the subscriber id read here is the committed
    // one. When the address has signed up again since, its log rows belong to the new subscriber
    // and stay. The Blocked row that a "keep blocked" erasure leaves is not a sign-up: it receives
    // no email and has no log rows of its own, so it does not keep the log rows. The email log
    // stores each recipient lower-cased, so a plain comparison matches and can use the recipient
    // index.
    private async Task ForgetErasedAddressAsync(ClaimedRecipient recipient, CancellationToken cancellationToken)
    {
        var erased = await dbContext.NotificationSendRecipients
            .AnyAsync(r => r.Id == recipient.RecipientId && r.SubscriberId == null, cancellationToken);
        if (!erased) return;

        var email = EmailAddressNormaliser.Normalise(recipient.Email);
        if (await dbContext.Subscribers.AnyAsync(
                s => s.EmailNormalised == email && s.Origin != "Blocked", cancellationToken)) return;

        await dbContext.EmailLogEntries
            .Where(e => e.Recipient == email)
            .ExecuteDeleteAsync(cancellationToken);
    }

    // Both forget statements, for a row the worker has just settled.
    private async Task ForgetErasedRecipientAsync(ClaimedRecipient recipient, CancellationToken cancellationToken)
    {
        await ForgetErasedAddressAsync(recipient, cancellationToken);
        await ForgetSentToAddressAsync(recipient, cancellationToken);
    }

    // The worker has settled an erased row, so the row no longer needs the address it was sent to.
    private Task ForgetSentToAddressAsync(ClaimedRecipient recipient, CancellationToken cancellationToken) =>
        dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipient.RecipientId && r.SubscriberId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SentToEmail, (string?)null), cancellationToken);

    // A summary skipped because its subscriber moved address went to no one, so the row has no
    // use for the old address and drops it in the same statement.
    public async Task<bool> MarkSkippedAsync(
        ClaimedRecipient recipient, string reason, CancellationToken cancellationToken = default)
    {
        var forgetAddress = reason == NotificationRecipientStates.AddressChanged;
        var changed = await StillClaimed(recipient)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Skipped")
                .SetProperty(r => r.SkipReason, reason)
                .SetProperty(r => r.SentToEmail, r => forgetAddress ? null : r.SentToEmail),
                cancellationToken) > 0;

        if (changed)
        {
            await CompleteSendIfDrainedAsync(recipient.SendId, cancellationToken);
            await ForgetSentToAddressAsync(recipient, cancellationToken);
        }

        return changed;
    }

    // The row while this worker's claim on it holds: still Sending, with the token that this claim
    // wrote. Every claim writes a new token, so a reclaim after the lease expired no longer
    // matches. The attempt count is not used: it goes down as well as up (an attempt given back,
    // or a retry that sets it to zero), so a later claim can have the same count as a lost one.
    // See the comment on the Mark methods in INotificationOutbox.
    private IQueryable<NotificationSendRecipient> StillClaimed(ClaimedRecipient recipient) =>
        dbContext.NotificationSendRecipients.Where(r =>
            r.Id == recipient.RecipientId && r.Status == "Sending" && r.ClaimToken == recipient.ClaimToken);

    // Stopping cannot recall what has already gone. The header is stamped first, and only when the
    // send has not already been stopped or finished, so no worker claims anything more the moment
    // this commits, and a send that has already finished cannot have its history rewritten by a
    // stray stop. Rows a worker is already holding finish on their own; the drain's own per-row
    // check (see NotificationOutboxJob) is what stops the rest of that worker's batch.
    public async Task<SendStopOutcome> CancelAsync(
        Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault,
            // and this method tracks nothing of its own, but the same discipline every other
            // retried delegate in this module follows.
            dbContext.ChangeTracker.Clear();
            var now = _clock.GetUtcNow().UtcDateTime;

            // Stamped before the sweep, in the same transaction and on the same row order
            // ApplyAsync's own re-queue decision and MarkFailedAsync's stop check both lock: send
            // row first, recipient rows second. That order means none of the three can ever
            // interleave with one holding the send lock while another writes a recipient row —
            // whichever commits first is the one the others see.
            var stamped = await dbContext.NotificationSends
                .Where(s => s.Id == sendId && s.CancelledAtUtc == null && s.CompletedAtUtc == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CancelledAtUtc, now)
                    .SetProperty(s => s.CancelledBy, userId),
                    cancellationToken);

            if (stamped == 0)
            {
                var header = await dbContext.NotificationSends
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
            // the re-queue takes on the send row above, not by this sweep running twice. A Pending
            // row with a reference may have gone already, so it is left for the drain to ask
            // Notify, and it counts as in flight.
            var stopped = await dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.Status == "Pending" && r.UnconfirmedClientReference == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Skipped")
                    .SetProperty(r => r.SkipReason, "SendCancelled"),
                    cancellationToken);

            // Changes held for a summary that has not been built yet are dropped with the send. A
            // held row whose change has already gone into a summary keeps its reason: that email
            // is out of this send's hands. The delete comes first and marks only the rows of the
            // items it actually removed. A gather that takes an item at the same moment holds the
            // item's row lock: the delete waits, sees the item is now gathered, and leaves it, so
            // its row keeps its reason.
            var heldRows = (await dbContext.Database
                .SqlQuery<int>($"""
                    WITH gone AS (
                        DELETE FROM notification_digest_items
                        WHERE notification_send_id = {sendId} AND digest_recipient_id IS NULL
                        RETURNING page_subscription_id),
                    marked AS (
                        UPDATE notification_send_recipients r
                        SET skip_reason = {"SendCancelled"}
                        FROM page_subscriptions ps
                        WHERE ps.id IN (SELECT page_subscription_id FROM gone)
                          AND r.notification_send_id = {sendId}
                          AND r.subscriber_id = ps.subscriber_id
                          AND r.skip_reason = {NotificationRecipientStates.HeldForDigest}
                        RETURNING r.id)
                    SELECT COUNT(*)::int AS "Value" FROM marked
                    """)
                .ToListAsync(cancellationToken)).Single();
            stopped += heldRows;

            var inFlight = await dbContext.NotificationSendRecipients
                .CountAsync(r => r.NotificationSendId == sendId
                    && (r.Status == "Sending" || (r.Status == "Pending" && r.UnconfirmedClientReference != null)),
                    cancellationToken);
            var alreadySent = await dbContext.NotificationSendRecipients
                .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent", cancellationToken);

            if (inFlight == 0)
            {
                await dbContext.NotificationSends
                    .Where(s => s.Id == sendId && s.CompletedAtUtc == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.CompletedAtUtc, now), cancellationToken);
            }

            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "NotificationSend",
                EntityId = sendId.ToString(),
                Action = "Stop",
                NewValues = JsonSerializer.Serialize(new { stopped, inFlight, alreadySent }),
                Timestamp = now,
                UserId = userId
            });
            await dbContext.SaveChangesAsync(cancellationToken);

            return new SendStopOutcome(SendStopResult.Stopped, stopped, inFlight, alreadySent);
        }, cancellationToken);

    public Task<bool> IsSendCancelledAsync(Guid sendId, CancellationToken cancellationToken = default) =>
        dbContext.NotificationSends
            .Where(s => s.Id == sendId)
            .Select(s => s.CancelledAtUtc != null)
            .SingleOrDefaultAsync(cancellationToken);

    // The database clock, for everything that writes or compares claimed_at_utc. Every pod then
    // judges a lease by the same clock, whatever its own clock says. The back-off, the pause and
    // the time budget stay on the injected clock: each is written and read by the same pod's
    // clock family, and a small skew only moves a wait by that skew.
    internal static async Task<DateTime> DatabaseNowAsync(IPortalDbContext dbContext, CancellationToken cancellationToken) =>
        DateTime.SpecifyKind(
            await dbContext.Database.SqlQuery<DateTime>($"SELECT now() AT TIME ZONE 'UTC' AS \"Value\"")
                .SingleAsync(cancellationToken),
            DateTimeKind.Utc);

    private Task<DateTime> DatabaseNowAsync(CancellationToken cancellationToken) =>
        DatabaseNowAsync(dbContext, cancellationToken);

    // Recovers rows the claim will never offer again on its own, past the same lease the claim
    // uses to tell a dead worker from a slow one. Each shape is idempotent and safe to run from
    // both replicas at once:
    //
    //   - it is Pending on a send that has since been stopped, and certainly did not go, so the
    //     claim excludes it permanently. It is recorded as not sent.
    //   - its subscriber was erased, so the claim skips it; it is recorded as not sent.
    //
    // Called at the top of every drain pass, so "sending" on the history screen never means
    // "abandoned" for longer than one lease plus one pass.
    public async Task<int> SettleAsync(CancellationToken cancellationToken = default)
    {
        var now = await DatabaseNowAsync(cancellationToken);
        var leaseExpiry = now.Subtract(SendingLease);

        // A Sending row can reach this column-less: a row a pre-upgrade pod claimed before
        // claimed_at_utc existed, or (belt and braces) any other way a Sending row ends up with no
        // timestamp. Stamped here rather than treated as already expired, so it starts its own
        // lease from now and the two checks below never have to special-case NULL.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE notification_send_recipients
            SET claimed_at_utc = {now}
            WHERE status = 'Sending' AND claimed_at_utc IS NULL
            """, cancellationToken);

        // A dead worker's row at the attempt ceiling is not failed here. It may have gone, and only
        // the drain can ask Notify, so the claim takes it back and reports the ceiling.

        // A dead worker's row on a stopped send is not settled here either. It may have gone, so
        // the claim takes it back and the drain asks Notify before it records the outcome.

        // The bookkeeping invariant behind the stop's safety guarantee: whatever race leaves a row
        // Pending on a send that has already been stopped — a re-queue that lands in the narrow
        // window before the stop's own lock, or any future re-queue path that does the same — this
        // catches it. No new claim can ever pick the row up (the claim excludes cancelled sends
        // outright), so without this it would say "waiting" for ever. A row with a reference may
        // have gone: the claim still offers it, so it is left for the drain to ask Notify.
        var strandedSendIds = await dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Skipped', skip_reason = 'SendCancelled'
                FROM notification_sends s
                WHERE s.id = r.notification_send_id
                  AND s.cancelled_at_utc IS NOT NULL
                  AND r.status = 'Pending'
                  AND r.unconfirmed_client_reference IS NULL
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        // A row whose subscriber was erased can never be claimed again. Erasure leaves a row inside
        // its lease to the worker that holds it. If that worker dies, the row stays Sending; if the
        // attempt fails and is retried, it goes back to Pending. Either way it is ended here, a
        // Sending row only once its lease has passed, so the send can complete.
        //
        // The worker that held such a row may have died after the mailer logged the email. The log
        // row for the erased address is removed first, unless the address has signed up again
        // since (as ForgetErasedAddressAsync does), and then the address on the row is cleared.
        await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM email_log_entries e
            USING notification_send_recipients r
            WHERE r.subscriber_id IS NULL
              AND ((r.status = 'Sending' AND r.claimed_at_utc <= {leaseExpiry})
                   OR r.status NOT IN ('Pending', 'Sending'))
              AND r.sent_to_email IS NOT NULL
              AND e.recipient = r.sent_to_email
              AND NOT EXISTS (
                  SELECT 1 FROM subscribers s
                  WHERE s.email_normalised = r.sent_to_email AND s.origin <> 'Blocked')
            """, cancellationToken);

        // A finished row can still hold the address when its worker died after the outcome was
        // committed by an older build. Its log row went above; the address goes here.
        await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE notification_send_recipients
            SET sent_to_email = NULL
            WHERE subscriber_id IS NULL
              AND sent_to_email IS NOT NULL
              AND status NOT IN ('Pending', 'Sending')
            """, cancellationToken);

        var erasedSendIds = await dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE notification_send_recipients r
                SET status = 'Skipped', skip_reason = 'Erased', sent_to_email = NULL
                WHERE r.subscriber_id IS NULL
                  AND (r.status = 'Pending'
                       OR (r.status = 'Sending' AND r.claimed_at_utc <= {leaseExpiry}))
                RETURNING r.notification_send_id
                """)
            .ToListAsync(cancellationToken);

        // Every open send with nothing left to do is stamped, not only the sends settled above. The
        // last row's outcome and the send's completion are two statements, so a worker that stops
        // between them leaves a finished send that nothing else would stamp. Open sends are few.
        await SendCompletion.CompleteDrainedAsync(
            dbContext, dbContext.NotificationSends, _clock.GetUtcNow().UtcDateTime, cancellationToken);

        return strandedSendIds.Count + erasedSendIds.Count;
    }

    // Stamps the send complete once no row is left to process, so the history can distinguish
    // "still going" from "finished, some failed".
    // A send is not finished while a change it held for a summary is still waiting: the summary
    // job completes it once it has gathered the last item.
    private Task CompleteSendIfDrainedAsync(Guid sendId, CancellationToken cancellationToken) =>
        SendCompletion.CompleteDrainedAsync(
            dbContext, dbContext.NotificationSends.Where(s => s.Id == sendId),
            _clock.GetUtcNow().UtcDateTime, cancellationToken);

    // The three facts the claim reads for each row, and RecheckAsync reads again just before the
    // send: the summary's address changed, the address is suppressed, and the person still follows
    // the list or page. Both statements name the recipient row r, its send s and its subscriber sub.
    // One text for both, so the claim and the recheck cannot disagree. The kinds are constants, so
    // they are part of the text and not parameters. StillSubscribed makes the same follow test in
    // LINQ for the resend guard and the follow welcome, and a parity test keeps the two the same.
    private const string SendTimeChecks = $"""
            (s.kind IN ('{NotificationSendKinds.DailyDigest}', '{NotificationSendKinds.WeeklyDigest}')
             AND r.sent_to_email IS DISTINCT FROM sub.email_normalised) AS "AddressChanged",
            EXISTS (
                SELECT 1 FROM subscribers x
                WHERE x.email_normalised = r.sent_to_email AND x.suppressed_at_utc IS NOT NULL
            ) AS "Suppressed",
            (CASE
                WHEN s.mailing_list_id IS NOT NULL THEN EXISTS (
                    SELECT 1 FROM list_subscriptions ls
                    JOIN subscribers y ON y.id = ls.subscriber_id
                    WHERE ls.mailing_list_id = s.mailing_list_id
                      AND y.email_normalised = r.sent_to_email
                      AND y.confirmed_at_utc IS NOT NULL)
                ELSE s.page_node_id IS NULL OR EXISTS (
                    SELECT 1 FROM page_subscriptions ps
                    JOIN subscribers y ON y.id = ps.subscriber_id
                    WHERE ps.page_node_id = s.page_node_id
                      AND y.email_normalised = r.sent_to_email
                      AND y.confirmed_at_utc IS NOT NULL)
            END) AS "StillFollowing"
        """;

    // Adds SendTimeChecks to the end of a statement as SQL text. A value put in a hole of an
    // interpolated statement becomes a parameter, so the checks cannot go in a hole. The holes of
    // the statement itself stay parameters.
    private static FormattableString WithSendTimeChecks(FormattableString statement) =>
        FormattableStringFactory.Create(
            statement.Format + SendTimeChecks.Replace("{", "{{").Replace("}", "}}"),
            statement.GetArguments());

    private sealed class RecheckedRow
    {
        public bool AddressChanged { get; set; }
        public bool Suppressed { get; set; }
        public bool StillFollowing { get; set; }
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
        public Guid? MailingListId { get; set; }
        public string Kind { get; set; } = string.Empty;
        public string? SentBy { get; set; }
        public int Attempts { get; set; }
        public Guid ClaimToken { get; set; }
        public bool SignedIn { get; set; }
        public bool Suppressed { get; set; }
        public bool StillFollowing { get; set; }
        public bool AddressChanged { get; set; }
        public string? UnconfirmedClientReference { get; set; }
        public bool Reclaimed { get; set; }
        public DateTime? FirstFailedAtUtc { get; set; }
        public bool AtCeiling { get; set; }
        public bool TimeBudgetSpent { get; set; }
        public bool PastNotifyRetention { get; set; }
    }

    // Shared with the reconciler's technical-failure re-queue, which needs the same ceiling to
    // decide when a re-send attempt should stop and write a terminal status instead.
    internal const int MaxAttempts = 5;
}
