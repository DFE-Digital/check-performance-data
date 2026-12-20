using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Turns Notify's delivery statuses into recorded outcomes and, where the evidence warrants it,
// suppressed addresses.
//
// Runs entirely by polling rather than a callback. The web app sits behind an ingress that hands
// pods plain HTTP, review apps are per-PR and ephemeral (so a callback URL registered against a
// Notify service could never follow them), and nobody watches delivery in real time — polling costs
// nothing but the API key the worker already holds, and needs no new inbound route or secret.
//
// Both worker replicas run this safely: the claim below is a lease taken with
// FOR UPDATE SKIP LOCKED (see NotificationOutbox.ClaimAsync for the same pattern on the send side),
// so two replicas never poll the same send at once, and every write this class makes is
// conditional (WHERE delivery_status IS NULL / WHERE suppressed_at_utc IS NULL) so even a lease that
// expires mid-pass and gets picked up twice writes its outcome and its audit row exactly once. The
// one exception is the derived consecutive-temporary-failure read, which two replicas resolving
// different sends for the same address at once could each evaluate without seeing the other's
// still-uncommitted write — that path takes a transaction-scoped pg_advisory_xact_lock (see the
// temporary-failure branch below), unlike a session-scoped lock, which would be silently granted to
// the next caller once this pooled, retried connection returns between statements. Where a lock
// needs its own dedicated connection instead, PostgresContentStagingLock is the pattern to copy.
//
// A message that never resolves within Notify's own retention window is written
// "unknown-after-retention" rather than left blank — an honest terminal value, and one that stops
// this reconciler asking Notify about it again.
//
// The same pass also records Notify's answer on the email log. Page-change emails take it from the
// per-send loop above; every other sent email is looked up by message id, a bounded number per run.
// That part is display only: it never suppresses an address and never re-queues a message, and its
// writes are conditional on delivery_status IS NULL, so overlapping passes are safe.
public sealed class DeliveryStatusReconciler(
    IPortalDbContext dbContext,
    INotifyDeliveryStatusClient statusClient,
    ICurrentUserService currentUser,
    ILogger<DeliveryStatusReconciler> logger,
    TimeProvider? clock = null) : IDeliveryStatusReconciler
{
    private static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(7);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FinaliseAfter = TimeSpan.FromDays(8);
    private const int MaxSendsPerPass = 20;

    // A pass claims more batches while each one comes back full, up to this many. A backlog then
    // drains several times faster than one batch a run, and a quiet run still makes one claim.
    private const int MaxBatchesPerPass = 5;

    // Consecutive resolved sends a temporary-failure has to appear in, unbroken, before the address
    // is suppressed. Derived from the rows each time rather than counted: a counter would
    // double-count when two passes overlap and go wrong when sends resolve out of order —
    // this query is idempotent and order-independent by construction.
    private const int ConsecutiveTemporaryFailuresToSuppress = 3;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<ReconcileSummary> ReconcileDueAsync(
        DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var passStarted = _clock.GetTimestamp();
        int sendsExamined = 0, apiCalls = 0, recorded = 0, suppressed = 0, requeued = 0, expired = 0;

        // A send with nothing left to ask Notify about needs no claim slot of its own.
        await FinaliseSendsWithNothingOutstandingAsync(nowUtc, cancellationToken);

        var behind = false;
        for (var batch = 0; batch < MaxBatchesPerPass; batch++)
        {
            var claimed = await ClaimDueSendsAsync(PassNow(nowUtc, passStarted), cancellationToken);

            for (var i = 0; i < claimed.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var send = claimed[i];
                sendsExamined++;

                try
                {
                    var outcome = await ReconcileSendAsync(send.SendId, nowUtc, passStarted, cancellationToken);
                    recorded += outcome.Recorded;
                    suppressed += outcome.Suppressed;
                    requeued += outcome.Requeued;
                    expired += outcome.Expired;
                    apiCalls += outcome.ApiCalls;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Caught broadly rather than narrowed to the Notify and transport exceptions this
                    // pass expects: a claimed send left mid-reconciliation by any other failure — a
                    // database error, a bug in a status handler — must not stop the remaining claimed
                    // sends from being examined too. The lease already set on the claim is the retry:
                    // this send simply stays due and is tried again next pass. Logged with the send id,
                    // never an address.
                    logger.LogWarning(
                        "Could not reconcile delivery status for send {SendId}; it will be retried on the next pass. {ExceptionType}: {Error}",
                        send.SendId, ex.GetType().Name, SendErrorText.Redact(ex.Message));
                }

                // A long batch can outlast the lease it was claimed with. The sends still to come
                // get a fresh lease, so another replica does not take them meanwhile.
                await RenewLeasesAsync(claimed.Skip(i + 1), PassNow(nowUtc, passStarted), cancellationToken);
            }

            behind = claimed.Count == MaxSendsPerPass;
            if (!behind) break;
        }

        // A last batch that is exactly full is not a backlog by itself: warn only when one more
        // send is due that this pass did not take.
        if (behind && await AnyDueSendAsync(PassNow(nowUtc, passStarted), cancellationToken))
        {
            // Every batch came back full, so more sends are due than a pass examines. Statuses,
            // and the suppressions they cause, arrive late until the backlog clears.
            logger.LogWarning(
                "Delivery status reconciliation is behind: {Batches} full batches of {BatchSize} sends were " +
                "examined and more sends are still due.",
                MaxBatchesPerPass, MaxSendsPerPass);
        }

        var (logChecked, logRecorded) = await ReconcileEmailLogByIdAsync(nowUtc, cancellationToken);

        var summary = new ReconcileSummary(
            sendsExamined, apiCalls, recorded, suppressed, requeued, expired, logChecked, logRecorded);

        if (logChecked > 0)
        {
            logger.LogInformation(
                "Email log delivery status: {Checked} email(s) looked up by id, {Recorded} status(es) recorded.",
                logChecked, logRecorded);
        }

        if (sendsExamined > 0)
        {
            logger.LogInformation(
                "Delivery status reconciliation: {SendsExamined} send(s) examined, {ApiCalls} Notify " +
                "call(s), {StatusesRecorded} status(es) recorded, {Suppressed} address(es) suppressed, " +
                "{Requeued} re-queued, {ExpiredUnknown} expired unknown.",
                summary.SendsExamined, summary.ApiCalls, summary.StatusesRecorded, summary.Suppressed,
                summary.Requeued, summary.ExpiredUnknown);
        }

        return summary;
    }

    // ── Claiming ────────────────────────────────────────────────────────────

    // The pass's own time, moved on by however long the pass has run so far.
    private DateTime PassNow(DateTime nowUtc, long passStarted) => nowUtc + _clock.GetElapsedTime(passStarted);

    private async Task RenewLeasesAsync(IEnumerable<ClaimedSendRow> rest, DateTime now, CancellationToken cancellationToken)
    {
        var ids = rest.Select(r => r.SendId).ToArray();
        if (ids.Length == 0) return;
        var lease = now.Add(Lease);
        await dbContext.NotificationSends
            .Where(s => ids.Contains(s.Id) && s.DeliveryReconciledAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryNextCheckAtUtc, lease), cancellationToken);
    }

    // A send whose rows are all settled, with no email waiting for a status (every row failed or
    // was skipped, or every status is in), is finished with in one statement. Without this each
    // such send takes a claim slot for a pass that asks Notify nothing. The same rule as the
    // per-send pass: a queued or sending row keeps the send due.
    private Task<int> FinaliseSendsWithNothingOutstandingAsync(DateTime nowUtc, CancellationToken cancellationToken) =>
        dbContext.NotificationSends
            .Where(s => s.DeliveryReconciledAtUtc == null
                && !dbContext.NotificationSendRecipients.Any(r => r.NotificationSendId == s.Id
                    && (r.Status == "Pending" || r.Status == "Sending"
                        || (r.Status == "Sent" && r.DeliveryStatus == null))))
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryReconciledAtUtc, nowUtc), cancellationToken);

    // Which sends a pass takes: never-checked sends first, then those whose next check fell due
    // longest ago, then the oldest. Ordering by age alone would let a full pass's worth of old
    // sends that keep falling due again (held sends, or ones Notify has nothing on yet) take every
    // slot on every pass ahead of newer sends that have never been looked at; ordering by when
    // each fell due rotates them.
    //
    // The claimed sends come back oldest first, and the pass examines them in that order, so a
    // status that resolved between two others for the same address is recorded before the newer
    // one is evaluated against it. UPDATE ... RETURNING does not keep the order of the CTE it
    // joins to: once the table is large enough for the planner to hash-join the claimed ids
    // against a scan, rows come back in storage order, so the order is applied to the result.
    private async Task<List<ClaimedSendRow>> ClaimDueSendsAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        var lease = nowUtc.Add(Lease);

        return await dbContext.Database
            .SqlQuery<ClaimedSendRow>($"""
                WITH due AS (
                    SELECT id FROM notification_sends
                    WHERE delivery_reconciled_at_utc IS NULL
                      AND (delivery_next_check_at_utc IS NULL OR delivery_next_check_at_utc <= {nowUtc})
                    ORDER BY delivery_next_check_at_utc NULLS FIRST, created_at_utc
                    LIMIT {MaxSendsPerPass}
                    FOR UPDATE SKIP LOCKED
                ),
                claimed AS (
                    UPDATE notification_sends s
                    SET delivery_next_check_at_utc = {lease}
                    FROM due WHERE s.id = due.id
                    RETURNING s.id, s.created_at_utc
                )
                SELECT id AS "SendId" FROM claimed
                ORDER BY created_at_utc, id
                """)
            .ToListAsync(cancellationToken);
    }

    private Task<bool> AnyDueSendAsync(DateTime nowUtc, CancellationToken cancellationToken) =>
        dbContext.NotificationSends.AnyAsync(
            s => s.DeliveryReconciledAtUtc == null
                && (s.DeliveryNextCheckAtUtc == null || s.DeliveryNextCheckAtUtc <= nowUtc),
            cancellationToken);

    // ── Email log ───────────────────────────────────────────────────────────

    // Looked up one by one per run, never-checked rows first, oldest first. Small on purpose: this
    // is display only.
    private const int MaxEmailLogLookupsPerPass = 50;

    // A client reference that is a send id. Those rows are written from the send's own page loop,
    // except a resend from the email log: it keeps the send id as its reference, but it can go
    // after the send is finished with, so it is looked up by id like any other email.
    private const string SendIdPattern = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$";

    // Copies terminal statuses onto the email log rows that carry the same Notify message id. One
    // statement for the whole page. Conditional on delivery_status IS NULL, so a repeat or an
    // overlapping pass writes each row once.
    private async Task MirrorToEmailLogAsync(
        IReadOnlyList<NotifyMessageStatus> messages, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (messages.Count == 0) return;

        var ids = messages.Select(m => m.Id).ToArray();
        var statuses = messages.Select(m => m.Status).ToArray();
        var times = messages
            .Select(m => DateTime.SpecifyKind(m.CompletedAtUtc ?? nowUtc, DateTimeKind.Utc))
            .ToArray();

        await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE email_log_entries e
            SET delivery_status = v.status, delivery_status_at_utc = v.at_utc
            FROM unnest({ids}::text[], {statuses}::text[], {times}::timestamptz[]) AS v(id, status, at_utc)
            WHERE e.notify_message_id = v.id AND e.delivery_status IS NULL
            """, cancellationToken);
    }

    // The emails that do not belong to a send: confirmations, tests, previews, journey emails and
    // resends. Asks Notify by message id for a bounded number of them per run. Display only — it
    // never suppresses an address and never re-queues anything.
    private async Task<(int Checked, int Recorded)> ReconcileEmailLogByIdAsync(
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var cutoff = nowUtc - RetentionWindow;

        await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE email_log_entries
            SET delivery_status = {NotifyDeliveryStatus.UnknownAfterRetention}, delivery_status_at_utc = {nowUtc}
            WHERE outcome = 'Sent' AND notify_message_id IS NOT NULL AND delivery_status IS NULL
              AND created_at_utc < {cutoff}
              AND (client_reference IS NULL OR client_reference !~* {SendIdPattern} OR resend_of_id IS NOT NULL)
            """, cancellationToken);

        // Claimed with a lease, as the sends are. A row Notify is still sending gets its next look
        // after the lease, behind every row not yet looked at, so it cannot hold its place at the
        // head of the queue; and two replicas take different rows.
        //
        // A compromise: the email log has no column for the next look, so delivery_status_at_utc
        // holds it while delivery_status is still null. Nothing reads that column for a row with no
        // status, and the status write sets it to the real time.
        var lease = nowUtc.Add(Lease);
        var due = await dbContext.Database.SqlQuery<EmailLogLookupRow>($"""
            WITH due AS (
                SELECT id FROM email_log_entries
                WHERE outcome = 'Sent' AND notify_message_id IS NOT NULL AND delivery_status IS NULL
                  AND created_at_utc >= {cutoff}
                  AND (client_reference IS NULL OR client_reference !~* {SendIdPattern} OR resend_of_id IS NOT NULL)
                  AND (delivery_status_at_utc IS NULL OR delivery_status_at_utc <= {nowUtc})
                ORDER BY delivery_status_at_utc NULLS FIRST, created_at_utc, id
                LIMIT {MaxEmailLogLookupsPerPass}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE email_log_entries e
            SET delivery_status_at_utc = {lease}
            FROM due WHERE e.id = due.id
            RETURNING e.id AS "Id", e.notify_message_id AS "NotifyMessageId"
            """).ToListAsync(cancellationToken);

        int looked = 0, recorded = 0, consecutiveFailures = 0;

        foreach (var row in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                looked++;
                var status = await statusClient.GetEmailStatusByIdAsync(row.NotifyMessageId, cancellationToken);
                consecutiveFailures = 0;

                // Notify has no record: it answers this way for an id it never held as well as one
                // past its retention. Written as unknown so the row stops taking a slot every run.
                if (status is not null && !NotifyDeliveryStatus.IsTerminalFromNotify(status.Status)) continue;

                var newStatus = status?.Status ?? NotifyDeliveryStatus.UnknownAfterRetention;
                var at = status?.CompletedAtUtc ?? nowUtc;
                var written = await dbContext.EmailLogEntries
                    .Where(e => e.Id == row.Id && e.DeliveryStatus == null)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(e => e.DeliveryStatus, newStatus)
                        .SetProperty(e => e.DeliveryStatusAtUtc, at), cancellationToken);
                recorded += written;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One failed look-up must not stop the others. Three in a row mean Notify is not
                // answering, so the rest wait for the next run.
                logger.LogWarning(
                    "Could not look up the delivery status of email log entry {EntryId}. {ExceptionType}: {Error}",
                    row.Id, ex.GetType().Name, SendErrorText.Redact(ex.Message));
                if (++consecutiveFailures >= 3) break;
            }
        }

        return (looked, recorded);
    }

    private sealed class EmailLogLookupRow
    {
        public Guid Id { get; set; }
        public string NotifyMessageId { get; set; } = string.Empty;
    }

    // ── Per-send reconciliation ─────────────────────────────────────────────

    private async Task<SendOutcome> ReconcileSendAsync(
        Guid sendId, DateTime nowUtc, long passStarted, CancellationToken cancellationToken)
    {
        var outstanding = await dbContext.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.Status == "Sent"
                     && r.NotifyMessageId != null && r.DeliveryStatus == null)
            .Select(r => new OutstandingRow
            {
                RecipientId = r.Id,
                NotifyMessageId = r.NotifyMessageId!,
                SentAtUtc = r.SentAtUtc,
                Attempts = r.Attempts,
                Email = r.SubscriberId != null ? r.SentToEmail : null
            })
            .ToListAsync(cancellationToken);

        int calls = 0, recorded = 0, suppressed = 0, requeued = 0;

        // TryAdd, not ToDictionary: a repeated message id must not stop the rest of the send being
        // reconciled. The first row with an id is the one asked about.
        var live = new Dictionary<string, OutstandingRow>(StringComparer.Ordinal);
        foreach (var outstandingRow in outstanding.Where(o => o.SentAtUtc is null || o.SentAtUtc >= nowUtc - RetentionWindow))
            live.TryAdd(outstandingRow.NotifyMessageId, outstandingRow);

        if (live.Count > 0)
        {
            var stillLive = new HashSet<string>(live.Keys, StringComparer.Ordinal);
            string? olderThanId = null;

            // A ceiling on top of the natural stopping conditions below: a response that keeps
            // claiming more is available, whether from a genuine API change or a cursor that never
            // advances, must not turn this into an unbounded loop. Sized from every message Notify
            // could actually have on file for this send — SUM(attempts) counts a resolved message
            // once and a technical-failure re-queue's extra attempts too — not from how many are
            // still outstanding: on a large send where most of it has already resolved, the live
            // remainder can sit far down Notify's own newest-first list, past where a ceiling sized
            // on live.Count alone would ever reach.
            var totalAttempts = await dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId)
                .SumAsync(r => r.Attempts, cancellationToken);
            var maxPages = (int)Math.Ceiling(Math.Max(totalAttempts, live.Count) / 250.0) + 2;

            while (calls < maxPages)
            {
                // A send with many pages can outlast the lease its claim set, so the lease is
                // renewed before each page and no other replica takes the send meanwhile.
                await RenewLeasesAsync(
                    [new ClaimedSendRow { SendId = sendId }], PassNow(nowUtc, passStarted), cancellationToken);

                var page = await statusClient.GetEmailStatusesByReferenceAsync(
                    sendId.ToString(), olderThanId, cancellationToken);
                calls++;

                if (page.Messages.Count == 0) break;

                // Every terminal message Notify returns for this send goes on the email log, not only
                // the ones still outstanding on a recipient: an earlier attempt of a re-queued
                // message has its own log row.
                await MirrorToEmailLogAsync(
                    page.Messages.Where(m => NotifyDeliveryStatus.IsTerminalFromNotify(m.Status)).ToList(),
                    nowUtc, cancellationToken);

                foreach (var message in page.Messages)
                {
                    // Removed once seen, whether or not it has resolved: a message Notify is still
                    // sending will not resolve in this pass, so it must not keep the loop paging.
                    if (!stillLive.Remove(message.Id)) continue;
                    if (!NotifyDeliveryStatus.IsTerminalFromNotify(message.Status)) continue;

                    var row = live[message.Id];
                    var applied = await ApplyAsync(
                        row.RecipientId, message.Id, AddressSentTo(row, message), row.Attempts, sendId,
                        message.Status, message.CompletedAtUtc ?? nowUtc, nowUtc, cancellationToken);

                    switch (applied)
                    {
                        case ApplyOutcome.Recorded: recorded++; break;
                        case ApplyOutcome.RecordedAndSuppressed: recorded++; suppressed++; break;
                        case ApplyOutcome.Requeued: requeued++; break;
                        case ApplyOutcome.NoOp: break;
                    }
                }

                var newOlderThanId = page.Messages[^1].Id;
                // A cursor that never advances (a bug in the client, or an API that echoes the same
                // tail forever) would otherwise spin through the rest of the ceiling to no purpose.
                if (newOlderThanId == olderThanId) break;
                olderThanId = newOlderThanId;

                if (!page.HasMore || stillLive.Count == 0) break;
            }
        }

        var expired = await dbContext.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.Status == "Sent" && r.DeliveryStatus == null
                     && r.SentAtUtc != null && r.SentAtUtc < nowUtc - RetentionWindow)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.DeliveryStatus, NotifyDeliveryStatus.UnknownAfterRetention)
                .SetProperty(r => r.DeliveryStatusAtUtc, nowUtc), cancellationToken);

        var sendReference = sendId.ToString();
        await dbContext.EmailLogEntries
            .Where(e => e.ClientReference == sendReference && e.Outcome == "Sent" && e.NotifyMessageId != null
                     && e.DeliveryStatus == null && e.CreatedAtUtc < nowUtc - RetentionWindow)
            .ExecuteUpdateAsync(set => set
                .SetProperty(e => e.DeliveryStatus, NotifyDeliveryStatus.UnknownAfterRetention)
                .SetProperty(e => e.DeliveryStatusAtUtc, nowUtc), cancellationToken);

        var isHeld = await dbContext.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && (r.Status == "Pending" || r.Status == "Sending"),
            cancellationToken);

        var stillDraining = isHeld || await dbContext.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && r.Status == "Sent" && r.DeliveryStatus == null,
            cancellationToken);

        // FinaliseAfter is measured from when the send actually went out, not when it was
        // created: a send held by sending-off or a missing key can sit with Pending rows for far
        // longer than eight days, and finalising it anyway would stop it ever being claimed again
        // (the claim query requires delivery_reconciled_at_utc IS NULL) — so held rows are never
        // finalised on a timer, however old the send is.
        DateTime? pastFinaliseWindowSince = null;
        if (!isHeld)
        {
            var latestSentAtUtc = await dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.SentAtUtc != null)
                .MaxAsync(r => (DateTime?)r.SentAtUtc, cancellationToken);
            if (latestSentAtUtc is { } latest && latest < nowUtc - FinaliseAfter)
            {
                pastFinaliseWindowSince = latest;
            }
        }

        if (!stillDraining || pastFinaliseWindowSince is not null)
        {
            // Conditional, not only on the reads above: "Retry failed" can put rows back in the
            // queue after they were made. A send that holds queued rows again stays due. A Sent row
            // with no status keeps it due too, unless the finalise window forces the stamp: a resend
            // that landed after the reads above would never be asked about otherwise.
            var forced = pastFinaliseWindowSince is not null;
            await dbContext.NotificationSends
                .Where(s => s.Id == sendId && !dbContext.NotificationSendRecipients.Any(
                    r => r.NotificationSendId == sendId
                        && (r.Status == "Pending" || r.Status == "Sending"
                            || (!forced && r.Status == "Sent" && r.DeliveryStatus == null))))
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryReconciledAtUtc, nowUtc), cancellationToken);
        }
        else if (isHeld && live.Count == 0)
        {
            // Held with nothing outstanding to ask Notify about: claiming this send again on the
            // very next pass would spend one of the fixed per-pass claim slots for no Notify call
            // at all, for as long as it stays held. Pushed out well past the claim lease so a held
            // send stops competing with genuinely due ones every pass. The cost is that once its
            // held rows do go out, their delivery status may not be polled for up to an hour.
            await dbContext.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(s => s.DeliveryNextCheckAtUtc, nowUtc.AddHours(1)), cancellationToken);
        }

        return new SendOutcome(recorded, suppressed, requeued, expired, calls);
    }

    // The address a status is about. Notify says which address it sent to, and a sign-in can have
    // moved the subscriber to a new address since, so Notify's answer wins. The subscriber's
    // current address is the fallback when Notify gives none. A row an erasure anonymised stays
    // without an address: it must not suppress anything.
    private static string? AddressSentTo(OutstandingRow row, NotifyMessageStatus message) =>
        row.Email is null ? null
        : string.IsNullOrWhiteSpace(message.EmailAddress) ? row.Email
        : EmailAddressNormaliser.Normalise(message.EmailAddress);

    // One recipient's resolved status, applied atomically with whatever it triggers — a status
    // write can never land without its suppression (or its re-queue) in the same transaction.
    private async Task<ApplyOutcome> ApplyAsync(
        Guid recipientId, string notifyMessageId, string? email, int attempts, Guid sendId,
        string status, DateTime completedAtUtc, DateTime nowUtc, CancellationToken cancellationToken) =>
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault.
            // Without clearing, a prior attempt's AuditEntry object (added inside SuppressAddressAsync
            // below) would still be tracked as Added, and the retry's own Add would save a second copy
            // alongside it — the same hazard EgressRunRepository's retried delegates guard against.
            dbContext.ChangeTracker.Clear();

            if (status == NotifyDeliveryStatus.TechnicalFailure && attempts < NotificationOutbox.MaxAttempts)
            {
                // Locked rather than a plain read: a cancel landing between reading this flag and
                // writing the re-queue below would otherwise leave the row Pending forever — the
                // claim that drains the outbox already excludes cancelled sends, so nothing would
                // ever pick it back up. FOR UPDATE makes a concurrent CancelAsync's own update to
                // this row wait for this transaction, so the read this decision is based on cannot
                // go stale before the write that follows it.
                var cancelledAtUtc = await dbContext.Database
                    .SqlQuery<DateTime?>($"""SELECT cancelled_at_utc AS "Value" FROM notification_sends WHERE id = {sendId} FOR UPDATE""")
                    .SingleOrDefaultAsync(cancellationToken);

                // A cancelled send must not be revived by a re-queue. Write it terminal instead, below.
                if (cancelledAtUtc is null)
                {
                    var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, attempts - 1)));

                    var requeuedRows = await dbContext.NotificationSendRecipients
                        .Where(r => r.Id == recipientId && r.NotifyMessageId == notifyMessageId
                                 && r.DeliveryStatus == null)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(r => r.Status, "Pending")
                            .SetProperty(r => r.NotifyMessageId, (string?)null)
                            .SetProperty(r => r.NextAttemptAtUtc, nowUtc.Add(delay))
                            // A re-queue is a fresh run of attempts; an old stamp would put it straight
                            // on the long back-off, or park it.
                            .SetProperty(r => r.FirstFailedAtUtc, (DateTime?)null)
                            .SetProperty(r => r.LastError,
                                $"Notify reported a technical failure for message {notifyMessageId}; re-queued."),
                            cancellationToken);

                    if (requeuedRows == 0) return ApplyOutcome.NoOp;

                    await dbContext.NotificationSends.Where(s => s.Id == sendId)
                        .ExecuteUpdateAsync(
                            set => set.SetProperty(s => s.CompletedAtUtc, (DateTime?)null), cancellationToken);

                    return ApplyOutcome.Requeued;
                }
            }

            var written = await dbContext.NotificationSendRecipients
                .Where(r => r.Id == recipientId && r.NotifyMessageId == notifyMessageId && r.DeliveryStatus == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.DeliveryStatus, status)
                    .SetProperty(r => r.DeliveryStatusAtUtc, completedAtUtc), cancellationToken);

            // Another pass already recorded this message; writing nothing here is the point.
            if (written == 0) return ApplyOutcome.NoOp;

            // A row an erasure has already anonymised has no address left to suppress, and no
            // subscriber for the temporary-failure rule to evaluate an address's recent history
            // against — the status above is still recorded, which is everything this row can do.
            if (email is null)
            {
                return ApplyOutcome.Recorded;
            }

            if (status == NotifyDeliveryStatus.PermanentFailure)
            {
                var didSuppress = await SuppressAddressAsync(
                    email, SuppressionReasons.PermanentFailure, sendId, nowUtc, cancellationToken);
                return didSuppress ? ApplyOutcome.RecordedAndSuppressed : ApplyOutcome.Recorded;
            }

            if (status == NotifyDeliveryStatus.TemporaryFailure)
            {
                // Serialises the derived read across replicas: two sends for the same address
                // resolving at once would otherwise each evaluate under READ COMMITTED without
                // seeing the other's still-uncommitted write, and both undercount. Transaction-scoped
                // and released automatically at commit, so — unlike a session-scoped advisory lock —
                // it is safe to take on this pooled, retried connection.
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({email}))", cancellationToken);

                if (await EvaluateConsecutiveTemporaryFailuresAsync(email, cancellationToken))
                {
                    var didSuppress = await SuppressAddressAsync(
                        email, SuppressionReasons.RepeatedTemporaryFailure, sendId, nowUtc, cancellationToken);
                    return didSuppress ? ApplyOutcome.RecordedAndSuppressed : ApplyOutcome.Recorded;
                }
            }

            return ApplyOutcome.Recorded;
        }, cancellationToken);

    // Every subscriber row sharing this address, suppressed in one statement and audited one row at
    // a time. Conditional on suppressed_at_utc IS NULL, so a second pass or a second recipient
    // resolving to the same address writes nothing and audits nothing.
    private async Task<bool> SuppressAddressAsync(
        string email, string reason, Guid sendId, DateTime now, CancellationToken cancellationToken)
    {
        // Locks every row on the address in id order — see AddressSuppressionWriter — the same
        // order the suppressions admin lift and the identity merge take theirs.
        var suppressed = await AddressSuppressionWriter.SuppressAsync(
            dbContext, email, reason, AddressSuppressionWriter.Payload(new { reason, notificationSendId = sendId }),
            currentUser.UserId, now, cancellationToken);
        return suppressed.Count > 0;
    }

    // Derived, not counted — see the class comment. Reads every resolved, non-neutral send for the
    // address since it was last cleared (or ever, if never cleared), collapses to the latest row
    // per send, and checks whether the newest three are all temporary-failure.
    //
    // "Newest three" is newest by send creation time among resolved sends, not among all sends: a
    // send still awaiting a status (still Sending, or Pending because it has not drained yet) is
    // simply absent from this read rather than counted as neutral. A send that later resolves as
    // Delivered, in between two temporary failures that already triggered suppression, does not
    // retroactively undo it. This is accepted rather than guarded against — the suppression is a
    // signal to a human to look at the address, not an automatic irreversible action, and an admin
    // can always lift it once they have looked.
    private async Task<bool> EvaluateConsecutiveTemporaryFailuresAsync(string email, CancellationToken cancellationToken)
    {
        var clearedAtUtc = await dbContext.Subscribers
            .Where(s => s.EmailNormalised == email)
            .Select(s => s.SuppressionClearedAtUtc)
            .MaxAsync(cancellationToken);

        var rows = await dbContext.NotificationSendRecipients
            .Where(r => r.SubscriberId != null && r.SentToEmail == email
                     && (r.DeliveryStatus == NotifyDeliveryStatus.Delivered
                         || r.DeliveryStatus == NotifyDeliveryStatus.TemporaryFailure
                         || r.DeliveryStatus == NotifyDeliveryStatus.PermanentFailure)
                     && (clearedAtUtc == null || r.SentAtUtc > clearedAtUtc))
            .Select(r => new { r.NotificationSendId, r.SentAtUtc, r.DeliveryStatus })
            .ToListAsync(cancellationToken);

        var latestPerSend = rows
            .GroupBy(r => r.NotificationSendId)
            .Select(g => g.OrderByDescending(r => r.SentAtUtc).First())
            .OrderByDescending(r => r.SentAtUtc)
            .Take(ConsecutiveTemporaryFailuresToSuppress)
            .ToList();

        return latestPerSend.Count == ConsecutiveTemporaryFailuresToSuppress
            && latestPerSend.All(r => r.DeliveryStatus == NotifyDeliveryStatus.TemporaryFailure);
    }

    // ── Shapes ──────────────────────────────────────────────────────────────

    private sealed class ClaimedSendRow
    {
        public Guid SendId { get; set; }
    }

    private sealed class OutstandingRow
    {
        public Guid RecipientId { get; set; }
        public string NotifyMessageId { get; set; } = string.Empty;
        public DateTime? SentAtUtc { get; set; }
        public int Attempts { get; set; }

        // Null for a row an erasure has already anonymised — see ApplyAsync, which records the
        // status but skips suppression and the temporary-failure rule entirely for one of these.
        public string? Email { get; set; }
    }

    private enum ApplyOutcome { NoOp, Recorded, RecordedAndSuppressed, Requeued }

    private sealed record SendOutcome(int Recorded, int Suppressed, int Requeued, int Expired, int ApiCalls);
}
