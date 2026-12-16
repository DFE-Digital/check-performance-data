using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Gathers the page changes held for people who chose a daily or weekly summary into one summary
/// send for each cadence.
///
/// One transaction for each cadence does all of it: take a transaction-scoped advisory lock, check
/// that anything is held and that the summary template has a live version, load the held items,
/// write the run row for the cadence and London date, write the send with one recipient row for
/// each address, point every item at its address's row, and drop any row that got no item (its
/// items were unfollowed or their send stopped meanwhile), so the counts are what goes out. The unique index on the run row is what makes it happen once: a
/// second pass finds the row, and a second replica that read before the first committed either
/// waits on the lock and then finds the row, or meets the index and rolls back. Either way the
/// summary is queued once.
///
/// A period is done when a run exists for it or for any later period of the cadence. So a change
/// of the weekday or the hour, which can make the most recent due time fall before the last run,
/// never sends an extra summary. A period with nothing held is recorded at once, even when no
/// template version is live, so a quiet period never reports a problem.
///
/// It only queues. The outbox drain sends the rows.
/// </summary>
public sealed class NotificationDigestGatherer(
    IPortalDbContext dbContext,
    ISettingService settings,
    TimeProvider? clock = null,
    ILogger<NotificationDigestGatherer>? logger = null) : INotificationDigestGatherer
{
    // One lock key for each cadence: the daily and the weekly gathers do not need to wait for each
    // other. ASCII "DIGEST" followed by the cadence number, the convention the outbox lock uses.
    private const long LockKeyBase = 0x4449_4745_5354_0000L;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // Each cadence is gathered on its own, so a failure of one does not hold back the other. The
    // completion step runs once, after both.
    public async Task<IReadOnlyList<DigestGatherResult>> RunAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<DigestGatherResult>(2);
        foreach (var cadence in (string[])[DigestCadence.Daily, DigestCadence.Weekly])
        {
            try
            {
                results.Add(await GatherCadenceAsync(cadence, replaceThisPeriodsRun: false, cancellationToken));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The transaction rolled back. Start the next cadence from a clean tracker.
                dbContext.ChangeTracker.Clear();
                results.Add(new DigestGatherResult(cadence, DigestGatherStatus.Failed, Error: ex));
            }
        }

        await CompleteFinishedSendsAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
        return results;
    }

    public async Task<DigestGatherResult> RunCadenceAsync(string cadence, CancellationToken cancellationToken = default)
    {
        var result = await GatherCadenceAsync(cadence, replaceThisPeriodsRun: false, cancellationToken);
        await CompleteFinishedSendsAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
        return result;
    }

    public async Task<DigestGatherResult> RunCadenceAgainAsync(string cadence, CancellationToken cancellationToken = default)
    {
        var result = await GatherCadenceAsync(cadence, replaceThisPeriodsRun: true, cancellationToken);
        await CompleteFinishedSendsAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
        return result;
    }

    private async Task<DigestGatherResult> GatherCadenceAsync(
        string cadence, bool replaceThisPeriodsRun, CancellationToken cancellationToken)
    {
        if (cadence is not (DigestCadence.Daily or DigestCadence.Weekly))
        {
            throw new ArgumentOutOfRangeException(nameof(cadence), cadence, "A summary is Daily or Weekly.");
        }

        var now = _clock.GetUtcNow();
        var hour = await settings.GetIntAsync(SettingKeys.NotificationsDigestHour);
        var weekday = await settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday);
        if (!DigestSchedule.IsHourValid(hour) || !DigestSchedule.IsWeekdayValid(weekday))
        {
            logger?.LogWarning(
                "Summary schedule settings are out of range (hour {Hour}, weekday {Weekday}); using the defaults.",
                hour, weekday);
        }

        var period = DigestSchedule.PeriodDate(DigestSchedule.MostRecentDue(cadence, hour, weekday, now));

        DigestGatherResult result;
        if (!replaceThisPeriodsRun && await RunExistsAsync(cadence, period, cancellationToken))
        {
            result = new DigestGatherResult(cadence, DigestGatherStatus.AlreadyDone);
        }
        else
        {
            try
            {
                result = await GatherAsync(cadence, period, now, replaceThisPeriodsRun, cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
            })
            {
                // A second replica wrote this period's run row first. Its summary is the one.
                dbContext.ChangeTracker.Clear();
                result = new DigestGatherResult(cadence, DigestGatherStatus.AlreadyDone);
            }
        }

        return result;
    }

    // On or after: a run for a later period means this one is covered too (see the class summary).
    private Task<bool> RunExistsAsync(string cadence, DateOnly period, CancellationToken cancellationToken) =>
        dbContext.NotificationDigestRuns.AnyAsync(r => r.Cadence == cadence && r.PeriodDate >= period, cancellationToken);

    private async Task<DigestGatherResult> GatherAsync(
        string cadence, DateOnly period, DateTimeOffset now, bool replaceThisPeriodsRun,
        CancellationToken cancellationToken)
    {
        var nowUtc = now.UtcDateTime;
        var kind = cadence == DigestCadence.Daily ? NotificationSendKinds.DailyDigest : NotificationSendKinds.WeeklyDigest;

        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // The strategy re-runs this delegate on a transient fault; start from a clean tracker.
            dbContext.ChangeTracker.Clear();

            // Transaction-scoped: released at commit on this connection. A second replica waits here,
            // then finds the committed run row.
            var lockKey = LockKeyBase + (cadence == DigestCadence.Daily ? 1 : 2);
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);

            // A forced gather forgets this one period's run, inside the same transaction as the
            // gather, so a failure puts it back. Other periods and the other cadence are untouched.
            if (replaceThisPeriodsRun)
            {
                await dbContext.NotificationDigestRuns
                    .Where(r => r.Cadence == cadence && r.PeriodDate == period)
                    .ExecuteDeleteAsync(cancellationToken);
            }

            if (await RunExistsAsync(cadence, period, cancellationToken))
            {
                return new DigestGatherResult(cadence, DigestGatherStatus.AlreadyDone);
            }

            var run = new NotificationDigestRun
            {
                Id = Guid.NewGuid(), Cadence = cadence, PeriodDate = period, CreatedAtUtc = nowUtc
            };

            async Task<DigestGatherResult> RecordQuietPeriodAsync()
            {
                dbContext.NotificationDigestRuns.Add(run);
                await dbContext.SaveChangesAsync(cancellationToken);
                return new DigestGatherResult(cadence, DigestGatherStatus.NoItems);
            }

            // Cheap checks first. Only when something is held and the template is live does the
            // gather read the backlog and lock its subscribers, so a pass that has to wait for a
            // template (and the next pass, five minutes later) reads one row, not every held item.
            if (!await HeldItems(cadence).AnyAsync(cancellationToken))
            {
                return await RecordQuietPeriodAsync();
            }

            var template = await LiveTemplateVersionAsync(cadence, nowUtc, cancellationToken);
            if (template is null)
            {
                // Hold, never drop: no run row, so the next pass tries again.
                return new DigestGatherResult(cadence, DigestGatherStatus.TemplateNotLive);
            }

            var held = await LockHeldSubscribersAsync(await LoadHeldItemsAsync(cadence, cancellationToken), cancellationToken);
            if (held.Count == 0)
            {
                return await RecordQuietPeriodAsync();
            }

            dbContext.NotificationDigestRuns.Add(run);

            var (keep, _) = AudienceDedupe.Dedupe(held
                .DistinctBy(h => h.SubscriberId)
                .Select(h => new AudienceMember(h.SubscriberId, h.Email, h.SignedIn, h.SubscriberCreatedAtUtc)));
            var rowIdByEmail = keep.ToDictionary(m => m.Email, _ => Guid.NewGuid(), StringComparer.Ordinal);

            var sendId = Guid.NewGuid();
            run.NotificationSendId = sendId;
            // A summary is queued by the job, so the send and its audit entry name no user.
            var send = new NotificationSend
            {
                Id = sendId,
                Kind = kind,
                EmailTemplateVersionId = template.Id,
                RuleKey = null,
                // The subject of the template version the send uses, so send history shows the real subject.
                Subject = template.Subject,
                CreatedAtUtc = nowUtc,
                RecipientCount = keep.Count
            };

            // In subscriber id order, the order every other path locks subscriber rows in.
            var queued = QueuedSendRows.Create(
                send,
                keep.OrderBy(m => m.SubscriberId)
                    .Select(m => new QueuedRecipient(m.SubscriberId, "Pending", Id: rowIdByEmail[m.Email])),
                QueueAuditValues(sendId, kind, template.Id, keep.Count, held.Count));
            // The audit entry is added last, once the counts are known: audit rows cannot be updated.
            dbContext.NotificationSends.Add(queued.Send);
            dbContext.NotificationSendRecipients.AddRange(queued.Recipients);

            await dbContext.SaveChangesAsync(cancellationToken);

            if (BeforeItemsPointed is not null) await BeforeItemsPointed();

            // Point every item at its address's row, in one statement. An item deleted since it was
            // read (the person unfollowed), or whose send has been stopped since, is not updated.
            var itemIds = held.Select(h => h.ItemId).ToArray();
            var rowIds = held.Select(h => rowIdByEmail[h.Email]).ToArray();
            var pointed = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE notification_digest_items i
                SET digest_recipient_id = u.row_id
                FROM unnest({itemIds}, {rowIds}) AS u(item_id, row_id), notification_sends s
                WHERE i.id = u.item_id AND i.digest_recipient_id IS NULL
                  AND s.id = i.notification_send_id AND s.cancelled_at_utc IS NULL
                """, cancellationToken);

            // The recipients and the counts are the items actually pointed, not the ones read: a
            // row left with no item would be counted, then skipped as "nothing to send".
            var emptied = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM notification_send_recipients r
                WHERE r.notification_send_id = {sendId} AND r.status = 'Pending'
                  AND NOT EXISTS (SELECT 1 FROM notification_digest_items i WHERE i.digest_recipient_id = r.id)
                """, cancellationToken);
            var recipientCount = keep.Count - emptied;
            send.RecipientCount = recipientCount;
            queued.Audit.NewValues = JsonSerializer.Serialize(
                QueueAuditValues(sendId, kind, template.Id, recipientCount, pointed));
            dbContext.AuditEntries.Add(queued.Audit);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (recipientCount == 0)
            {
                await SendCompletion.CompleteDrainedAsync(
                    dbContext, dbContext.NotificationSends.Where(s => s.Id == sendId), nowUtc, cancellationToken);
            }

            return new DigestGatherResult(cadence, DigestGatherStatus.Queued, sendId, recipientCount, pointed);
        }, cancellationToken);
    }

    /// <summary>Runs after the held items are read and before their subscribers are locked. Tests
    /// use it to erase a subscriber at that moment.</summary>
    internal Func<Task>? BeforeSubscriberLock { get; init; }

    /// <summary>Runs after the recipient rows are written and before the items are pointed at them.
    /// Tests use it to unfollow or stop a send at that moment.</summary>
    internal Func<Task>? BeforeItemsPointed { get; init; }

    private static object QueueAuditValues(Guid sendId, string kind, Guid templateVersionId, int recipientCount, int items) =>
        new { sendId, kind, emailTemplateVersionId = templateVersionId, recipientCount, items };

    // Locks the subscriber rows of the held items, in subscriber id order (the order every other
    // path locks them in), so no erasure can remove one before the recipient rows are written. A
    // subscriber erased after the items were read is not returned, and its items are dropped here:
    // the erasure deleted them too. The de-duplication runs after this, so a shared mailbox whose
    // kept row was erased still gets its summary through the row that remains.
    private async Task<List<HeldItem>> LockHeldSubscribersAsync(
        List<HeldItem> held, CancellationToken cancellationToken)
    {
        if (held.Count == 0) return held;
        if (BeforeSubscriberLock is not null) await BeforeSubscriberLock();

        var subscriberIds = held.Select(h => h.SubscriberId).Distinct().ToArray();
        var locked = (await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM subscribers
                    WHERE id = ANY({subscriberIds})
                    ORDER BY id
                    FOR KEY SHARE
                    """)
                .ToListAsync(cancellationToken))
            .ToHashSet();
        return held.Where(h => locked.Contains(h.SubscriberId)).ToList();
    }

    private sealed record HeldItem(
        Guid ItemId, Guid SubscriberId, string Email, bool SignedIn, DateTime SubscriberCreatedAtUtc);

    // Items still waiting, from sends nobody stopped. A person who switched back to immediate still
    // has their waiting items go out in the next daily summary, so no item is stranded.
    private IQueryable<NotificationDigestItem> HeldItems(string cadence)
    {
        var items = dbContext.NotificationDigestItems
            .Where(i => i.DigestRecipientId == null && i.NotificationSend.CancelledAtUtc == null);
        return cadence == DigestCadence.Weekly
            ? items.Where(i => i.PageSubscription.Subscriber.DigestCadence == DigestCadence.Weekly)
            : items.Where(i => i.PageSubscription.Subscriber.DigestCadence != DigestCadence.Weekly);
    }

    private async Task<List<HeldItem>> LoadHeldItemsAsync(string cadence, CancellationToken cancellationToken)
    {
        return await HeldItems(cadence)
            .Select(i => new HeldItem(
                i.Id,
                i.PageSubscription.SubscriberId,
                i.PageSubscription.Subscriber.EmailNormalised,
                i.PageSubscription.Subscriber.UserSub != null,
                i.PageSubscription.Subscriber.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    private sealed record LiveTemplate(Guid Id, string Subject);

    private async Task<LiveTemplate?> LiveTemplateVersionAsync(string cadence, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var key = cadence == DigestCadence.Daily
            ? EmailTemplateCatalogue.DigestDailyKey : EmailTemplateCatalogue.DigestWeeklyKey;
        var templateId = await dbContext.EmailTemplates
            .Where(t => t.Key == key && t.ArchivedAtUtc == null)
            .Select(t => (Guid?)t.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (templateId is not { } id) return null;

        var windows = await EmailTemplateLiveVersions.WindowsAsync(dbContext, [id], cancellationToken);
        var live = EmailTemplateLiveVersions.LiveAt(windows.GetValueOrDefault(id, []), nowUtc);
        if (live is null) return null;

        return await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == id && v.VersionId == live && v.DeletedAtUtc == null)
            .Select(v => new LiveTemplate(v.Id, v.Subject))
            .SingleOrDefaultAsync(cancellationToken);
    }

    // A page-change send that held changes for summaries is finished when no row is waiting to be
    // sent and no change is waiting to be gathered. That covers the send whose items were all
    // gathered, and the send whose items were all deleted because everyone unfollowed or was erased.
    private async Task CompleteFinishedSendsAsync(DateTime nowUtc, CancellationToken cancellationToken) =>
        await SendCompletion.CompleteDrainedAsync(
            dbContext,
            dbContext.NotificationSends.Where(s => s.CancelledAtUtc == null
                && s.Recipients.Any(r => r.SkipReason == NotificationRecipientStates.HeldForDigest)),
            nowUtc, cancellationToken);
}
