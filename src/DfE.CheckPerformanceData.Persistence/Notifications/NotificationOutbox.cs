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
public sealed class NotificationOutbox : INotificationOutbox
{
    private readonly IPortalDbContext _dbContext;

    public NotificationOutbox(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Guid?> EnqueuePageChangeAsync(
        Guid pageNodeId, string subject, Guid? templateVersionId, string? userId, string? ruleKey,
        CancellationToken cancellationToken = default)
    {
        // Suppressed addresses are excluded here rather than at send time, so the recipient count
        // recorded on the send is the number of people who will actually be emailed. The check is
        // address-level (see AddressSuppression), not just this row's own flag, so a row that shares
        // a suppressed mailbox with another subscriber row is excluded too. Unconfirmed rows are
        // excluded for the same reason as suppression — nothing may email an address nobody has
        // proven.
        var subscriberIds = await _dbContext.PageSubscriptions
            .Where(s => s.PageNodeId == pageNodeId
                     && s.Subscriber.ConfirmedAtUtc != null
                     && !AddressSuppression.SuppressedEmails(_dbContext).Contains(s.Subscriber.EmailNormalised))
            .Select(s => s.SubscriberId)
            .Distinct()
            .ToListAsync(cancellationToken);

        // Nobody to tell. Writing an empty send would put a row in the history that says an email
        // went out when none did.
        if (subscriberIds.Count == 0) return null;

        var sendId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        _dbContext.NotificationSends.Add(new NotificationSend
        {
            Id = sendId,
            Kind = "PageChanged",
            PageNodeId = pageNodeId,
            EmailTemplateVersionId = templateVersionId,
            RuleKey = ruleKey,
            Subject = subject,
            CreatedAtUtc = now,
            CreatedBy = userId,
            RecipientCount = subscriberIds.Count
        });

        foreach (var subscriberId in subscriberIds)
        {
            _dbContext.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(),
                NotificationSendId = sendId,
                SubscriberId = subscriberId,
                Status = "Pending",
                CreatedAtUtc = now
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return sendId;
    }

    public async Task<IReadOnlyList<ClaimedRecipient>> ClaimAsync(
        int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize <= 0) return [];
        var now = DateTime.UtcNow;

        // FOR UPDATE SKIP LOCKED, not an advisory lock and not a plain SELECT-then-UPDATE.
        //
        // Production runs two worker replicas and none of the existing retention jobs takes any
        // lock, so two drains running at once is the normal case rather than an edge case. SKIP
        // LOCKED lets each worker take a disjoint batch without either waiting on the other, and
        // the UPDATE in the same statement means a claimed row cannot be claimed again even if this
        // process dies immediately afterwards — it is left Sending and reclaimed by the timeout
        // sweep rather than being sent twice.
        //
        // Cancelled sends are excluded in the same statement: a cancel must stop the remainder even
        // if a drain is already in flight.
        var claimed = await _dbContext.Database
            .SqlQuery<ClaimedRow>($"""
                WITH claimed AS (
                    SELECT r.id
                    FROM notification_send_recipients r
                    JOIN notification_sends s ON s.id = r.notification_send_id
                    WHERE r.status = 'Pending'
                      AND (r.next_attempt_at_utc IS NULL OR r.next_attempt_at_utc <= {now})
                      AND s.cancelled_at_utc IS NULL
                    ORDER BY r.created_at_utc
                    LIMIT {batchSize}
                    FOR UPDATE OF r SKIP LOCKED
                )
                UPDATE notification_send_recipients r
                SET status = 'Sending', attempts = r.attempts + 1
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
                    r.attempts                  AS "Attempts",
                    EXISTS (
                        SELECT 1 FROM subscribers x
                        WHERE x.email_normalised = sub.email_normalised AND x.suppressed_at_utc IS NOT NULL
                    ) AS "Suppressed"
                """)
            .ToListAsync(cancellationToken);

        return claimed
            .Select(r => new ClaimedRecipient
            {
                RecipientId = r.RecipientId,
                SendId = r.SendId,
                SubscriberId = r.SubscriberId,
                Email = r.Email,
                EmailTemplateVersionId = r.EmailTemplateVersionId,
                PageNodeId = r.PageNodeId,
                Attempts = r.Attempts,
                Suppressed = r.Suppressed
            })
            .ToList();
    }

    public async Task MarkSentAsync(
        Guid recipientId, string notifyMessageId, CancellationToken cancellationToken = default)
    {
        await _dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sent")
                .SetProperty(r => r.NotifyMessageId, notifyMessageId)
                .SetProperty(r => r.SentAtUtc, DateTime.UtcNow)
                .SetProperty(r => r.LastError, (string?)null),
                cancellationToken);

        await CompleteIfDrainedAsync(recipientId, cancellationToken);
    }

    public async Task MarkFailedAsync(
        Guid recipientId, string error, bool retryable, CancellationToken cancellationToken = default)
    {
        // Truncated: Notify's error bodies can be long, and the column is for diagnosis rather than
        // for a full transcript.
        var trimmed = error.Length > 900 ? error[..900] : error;

        if (!retryable)
        {
            // A 400 will fail identically however many times it is retried. Parking it as Failed is
            // what stops the job spinning on a malformed personalisation until somebody notices.
            await _dbContext.NotificationSendRecipients
                .Where(r => r.Id == recipientId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Failed")
                    .SetProperty(r => r.LastError, trimmed),
                    cancellationToken);

            await CompleteIfDrainedAsync(recipientId, cancellationToken);
            return;
        }

        var attempts = await _dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipientId)
            .Select(r => r.Attempts)
            .SingleOrDefaultAsync(cancellationToken);

        if (attempts >= MaxAttempts)
        {
            await _dbContext.NotificationSendRecipients
                .Where(r => r.Id == recipientId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Failed")
                    .SetProperty(r => r.LastError, trimmed),
                    cancellationToken);

            await CompleteIfDrainedAsync(recipientId, cancellationToken);
            return;
        }

        // Exponential back-off with the attempt count already incremented by the claim.
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Max(0, attempts - 1)));

        await _dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Pending")
                .SetProperty(r => r.LastError, trimmed)
                .SetProperty(r => r.NextAttemptAtUtc, DateTime.UtcNow.Add(delay)),
                cancellationToken);
    }

    public async Task MarkSkippedAsync(
        Guid recipientId, string reason, CancellationToken cancellationToken = default)
    {
        await _dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Skipped")
                .SetProperty(r => r.SkipReason, reason),
                cancellationToken);

        await CompleteIfDrainedAsync(recipientId, cancellationToken);
    }

    public async Task<int> CancelAsync(
        Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault,
            // and this method tracks nothing of its own, but the same discipline every other
            // retried delegate in this module follows.
            _dbContext.ChangeTracker.Clear();

            // Stamped before the sweep, in the same transaction and on the same row order
            // ApplyAsync's own re-queue decision locks: ApplyAsync's technical-failure branch takes
            // `SELECT cancelled_at_utc … FOR UPDATE` on the send row before it decides whether to
            // re-queue, then writes the recipient row. Cancelling in the same order — send row
            // first, recipient rows second — means the two can never interleave with the send row
            // written but the recipient row not yet swept, or vice versa: whichever of the two
            // transactions commits first is the one the other sees.
            await _dbContext.NotificationSends
                .Where(s => s.Id == sendId && s.CancelledAtUtc == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow)
                    .SetProperty(s => s.CancelledBy, userId),
                    cancellationToken);

            // Only Pending rows. A row already claimed by a worker is mid-flight, and one already
            // Sent cannot be recalled — the point of cancelling is to stop the remainder. A row
            // ApplyAsync re-queues to Pending after this statement has already run is caught by
            // ApplyAsync's own lock on the send row above, not by this sweep running twice.
            return await _dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.Status == "Pending")
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Skipped")
                    .SetProperty(r => r.SkipReason, "SendCancelled"),
                    cancellationToken);
        }, cancellationToken);

    // Stamps the send complete once no row is left to process, so the history can distinguish
    // "still going" from "finished, some failed".
    private async Task CompleteIfDrainedAsync(Guid recipientId, CancellationToken cancellationToken)
    {
        var sendId = await _dbContext.NotificationSendRecipients
            .Where(r => r.Id == recipientId)
            .Select(r => r.NotificationSendId)
            .SingleOrDefaultAsync(cancellationToken);

        if (sendId == Guid.Empty) return;

        var outstanding = await _dbContext.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId
                          && (r.Status == "Pending" || r.Status == "Sending"), cancellationToken);

        if (outstanding > 0) return;

        await _dbContext.NotificationSends
            .Where(s => s.Id == sendId && s.CompletedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CompletedAtUtc, DateTime.UtcNow),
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
        public int Attempts { get; set; }
        public bool Suppressed { get; set; }
    }

    // Shared with the reconciler's technical-failure re-queue, which needs the same ceiling to
    // decide when a re-send attempt should stop and write a terminal status instead.
    internal const int MaxAttempts = 5;
}
