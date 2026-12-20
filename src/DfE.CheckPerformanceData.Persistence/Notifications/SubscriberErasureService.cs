using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Erases every trace of one email address, physically, in one transaction. Follows the module's
/// one lock order (see NotificationOutbox's class comment): recipient rows first, then subscriber
/// rows, both ORDER BY id — so this can never deadlock against the delivery reconciler, a
/// suppression write, or the sign-in reconciler's merge, all of which take the same two tables in
/// the same order.
///
/// Send-recipient rows are anonymised rather than deleted (nulled subscriber_id, cleared
/// last_error), which is what keeps send history and statistics intact after the person they were
/// sent to no longer exists. Email log rows for the address are deleted outright: they hold the
/// address and the content of each email, and nothing else depends on them. The audit entry this
/// writes carries counts and row ids, never the address or a name — the automatic audit already redacts those on the Delete it also sees, but
/// this explicit entry is what actually says an erasure happened and who did it.
/// </summary>
public sealed class SubscriberErasureService(
    IPortalDbContext dbContext,
    IRateLimiter rateLimiter,
    TimeProvider? clock = null) : ISubscriberErasureService
{
    private const int MaxAttempts = 3;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<ErasurePreview?> PreviewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var email = await dbContext.Subscribers
            .Where(s => s.Id == id)
            .Select(s => s.EmailNormalised)
            .SingleOrDefaultAsync(cancellationToken);

        if (email is null) return null;

        var ids = await dbContext.Subscribers
            .Where(s => s.EmailNormalised == email)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        // IgnoreQueryFilters: memberships of a deleted list are still held data, so they count.
        var listCount = await dbContext.ListSubscriptions.IgnoreQueryFilters()
            .CountAsync(m => ids.Contains(m.SubscriberId), cancellationToken);
        var pageCount = await dbContext.PageSubscriptions
            .CountAsync(p => ids.Contains(p.SubscriberId), cancellationToken);
        var sentCount = await dbContext.NotificationSendRecipients
            .CountAsync(r => r.SubscriberId != null && ids.Contains(r.SubscriberId.Value), cancellationToken);

        return new ErasurePreview(email, ids.Count, listCount, pageCount, sentCount);
    }

    public async Task<ErasureResult> EraseAsync(
        Guid id, bool keepBlocked, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var outcome = await TryEraseAsync(id, keepBlocked, userId, expectedEmail, cancellationToken);
            if (outcome is { } result) return result;

            // The address gained or lost a row between the unlocked snapshot and the lock below —
            // a sign-in or an open sign-up landing at exactly the wrong moment. Rare, and safe to
            // retry: nothing has been written yet on a retried attempt.
        }

        throw new InvalidOperationException(
            "Could not erase a stable set of rows for this address after several attempts.");
    }

    private async Task<ErasureResult?> TryEraseAsync(
        Guid id, bool keepBlocked, string? userId, string? expectedEmail, CancellationToken cancellationToken) =>
        await dbContext.ExecuteInTransactionAsync<ErasureResult?>(async () =>
        {
            dbContext.ChangeTracker.Clear();

            var email = await dbContext.Subscribers
                .Where(s => s.Id == id)
                .Select(s => s.EmailNormalised)
                .SingleOrDefaultAsync(cancellationToken);

            if (email is null) return ErasureResult.NotFound;

            // The operator confirmed a specific address. If this row has moved to another one since
            // (a sign-in changed it), erasing "this row's address" would wipe people they never saw.
            if (expectedEmail is not null && !string.Equals(email, expectedEmail, StringComparison.OrdinalIgnoreCase))
            {
                return ErasureResult.AddressChanged;
            }

            // Ledger triggers (record_page_subscription_event / record_list_subscription_event)
            // read this to tag the Removed rows the cascade delete below fires as an erasure, not
            // an ordinary leave — see SubscriptionEventSources.
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('cpd.subscription_change_source', 'erasure', true)", cancellationToken);

            var snapshotIds = await dbContext.Subscribers
                .Where(s => s.EmailNormalised == email)
                .Select(s => s.Id)
                .OrderBy(x => x)
                .ToListAsync(cancellationToken);

            // Global lock order: recipient rows first, then subscriber rows, both ORDER BY id.
            await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT id FROM notification_send_recipients
                    WHERE subscriber_id = ANY({snapshotIds.ToArray()}) OR sent_to_email = {email}
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            var lockedIds = await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT id FROM subscribers
                    WHERE email_normalised = {email}
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            // The row itself must still be on this address once locked, or the address read above
            // was stale and the confirmation no longer describes what would be erased.
            if (!lockedIds.SequenceEqual(snapshotIds) || !lockedIds.Contains(id))
            {
                // A row appeared or vanished between the unlocked snapshot and the lock. Never
                // erase a partial set — signal the caller to retry against the now-current rows.
                return null;
            }

            var ids = lockedIds.ToArray();

            var skippedSendIds = await dbContext.Database.SqlQuery<Guid>($"""
                UPDATE notification_send_recipients SET status = 'Skipped', skip_reason = 'Erased'
                WHERE subscriber_id = ANY({ids}) AND status = 'Pending'
                RETURNING notification_send_id AS "Value"
                """).ToListAsync(cancellationToken);

            // A row still Sending once the subscriber is gone can never be claimed again (the claim
            // skips rows with no subscriber), so one whose worker has died would stay Sending for
            // ever. Past the same lease the claim uses, it is settled here; a row inside its lease
            // belongs to a live worker and is left to finish. When that worker records the outcome,
            // the outbox removes the log row the mailer wrote for the erased address; if the worker
            // dies, the outbox's settle pass ends the row once its lease has passed.
            var leaseExpiry = (await NotificationOutbox.DatabaseNowAsync(dbContext, cancellationToken))
                .Subtract(NotificationOutbox.SendingLease);
            skippedSendIds.AddRange(await dbContext.Database.SqlQuery<Guid>($"""
                UPDATE notification_send_recipients SET status = 'Skipped', skip_reason = 'Erased'
                WHERE subscriber_id = ANY({ids}) AND status = 'Sending' AND claimed_at_utc <= {leaseExpiry}
                RETURNING notification_send_id AS "Value"
                """).ToListAsync(cancellationToken));
            var pendingSkipped = skippedSendIds.Count;

            // The outbox stamps a send complete when its last row settles. Skipping rows here
            // is such a settling, so a send left with no waiting row is stamped now.
            var affectedSends = skippedSendIds.Distinct().ToArray();
            await SendCompletion.CompleteDrainedAsync(
                dbContext, dbContext.NotificationSends.Where(s => affectedSends.Contains(s.Id)),
                _clock.GetUtcNow().UtcDateTime, cancellationToken);

            var recipientsAnonymised = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE notification_send_recipients SET subscriber_id = NULL, last_error = NULL,
                    sent_to_email = CASE WHEN status = 'Sending' THEN sent_to_email END
                WHERE subscriber_id = ANY({ids})
                """, cancellationToken);

            // A send row keeps the address it went to, and the account it names can have moved to
            // another address since. Such a row is found by its own address, as tokens are, and the
            // moved account keeps its subscription. A row still being sent keeps the address until
            // its worker settles it.
            await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE notification_send_recipients SET sent_to_email = NULL
                WHERE sent_to_email = {email} AND status <> 'Sending'
                """, cancellationToken);

            var listCount = await dbContext.ListSubscriptions.IgnoreQueryFilters()
                .CountAsync(m => ids.Contains(m.SubscriberId), cancellationToken);
            var pageCount = await dbContext.PageSubscriptions
                .CountAsync(p => ids.Contains(p.SubscriberId), cancellationToken);
            var tokenCount = await dbContext.SubscriberTokens
                .CountAsync(t => ids.Contains(t.SubscriberId) || t.EmailNormalised == email, cancellationToken);

            // A token keeps the address it was sent to. A row that has since moved to another
            // address still holds tokens with this one, and the cascade below does not reach them.
            await dbContext.SubscriberTokens
                .Where(t => t.EmailNormalised == email)
                .ExecuteDeleteAsync(cancellationToken);

            // Physical delete by SQL, not tracked Remove: the cascades (list_subscriptions,
            // page_subscriptions, subscriber_tokens) and the ledger triggers fire either way, and
            // ExecuteDelete never risks the automatic audit's own Delete handling racing this
            // transaction's explicit Erase entry below.
            await dbContext.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken);

            await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE subscription_events SET subscriber_id = NULL WHERE subscriber_id = ANY({ids})
                """, cancellationToken);

            // The email log holds this address and the content of every email sent to it. Deleted
            // here, on this context and inside this transaction, rather than through IEmailLog
            // (which opens its own scope and commits on its own): a retried or failed erasure must
            // never leave the log half-cleared while the subscriber rows survive, or the reverse.
            // The log stores each recipient lower-cased, as the subscriber address is, so a plain
            // comparison matches and can use the recipient index.
            var emailLogRows = await dbContext.EmailLogEntries
                .Where(e => e.Recipient == email)
                .ExecuteDeleteAsync(cancellationToken);

            // The keys come from the same builder sign-up uses, so they name the mailbox it counted.
            foreach (var key in SignupRateLimitKeys.ForAddress(email))
            {
                await rateLimiter.ForgetAsync(key, cancellationToken);
            }

            var now = _clock.GetUtcNow().UtcDateTime;

            if (keepBlocked)
            {
                var blockedId = Guid.NewGuid();
                await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO subscribers
                        (id, user_sub, email_normalised, display_name, origin, confirmed_at_utc,
                         digest_cadence, suppressed_at_utc, suppression_reason, created_at_utc)
                    VALUES
                        ({blockedId}, NULL, {email}, NULL, 'Blocked', NULL,
                         'Immediate', {now}, 'manual', {now})
                    """, cancellationToken);

                dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Subscriber",
                    EntityId = blockedId.ToString(),
                    Action = "Suppress",
                    NewValues = JsonSerializer.Serialize(new { reason = "manual" }),
                    Timestamp = now,
                    UserId = userId
                });
            }

            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "Subscriber",
                EntityId = ids[0].ToString(),
                Action = "Erase",
                NewValues = JsonSerializer.Serialize(new
                {
                    erasedSubscriberIds = ids,
                    subscriberRows = ids.Length,
                    pageSubscriptions = pageCount,
                    listSubscriptions = listCount,
                    tokens = tokenCount,
                    sendRecipientsAnonymised = recipientsAnonymised,
                    pendingSendsSkipped = pendingSkipped,
                    emailLogRows,
                    keptBlocked = keepBlocked
                }),
                Timestamp = now,
                UserId = userId
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            return ErasureResult.Erased;
        }, cancellationToken);
}
