using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Folds a person's two possible identities — a DfE Sign-in subject and a bare confirmed address —
// into one subscriber row.
//
// This is the only part of the module that can silently corrupt data, and the only part whose
// failure is invisible until somebody receives two of everything or finds their unsubscribe link
// dead. Four cases, all in one transaction with both candidate rows locked in a fixed order.
public sealed class SubscriberReconciler(
    IPortalDbContext dbContext, ILogger<SubscriberReconciler> logger, TimeProvider? clock = null)
    : ISubscriberReconciler
{
    public async Task<ReconcileOutcome> ReconcileAsync(
        SubscriberIdentity identity, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identity.UserSub) || string.IsNullOrWhiteSpace(identity.Email))
            return ReconcileOutcome.NothingToDo;

        var email = EmailAddressNormaliser.Normalise(identity.Email);

        var outcome = ReconcileOutcome.NothingToDo;

        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // EnableRetryOnFailure re-runs this whole delegate on a transient fault (a deadlock
            // among them). Without clearing first, a prior attempt's Modified and Deleted entities
            // would still be tracked, and this attempt's own changes would be applied on top of
            // them rather than against a clean read.
            dbContext.ChangeTracker.Clear();

            // Recipient rows are locked first, before the subscriber rows below — the module's
            // fixed lock order (see NotificationOutbox's class comment), and the delivery
            // reconciler's ApplyAsync locks a recipient row (its own UPDATE) before it ever locks a
            // subscriber row (SuppressAddressAsync), so taking these first here is what keeps the
            // two paths from ever being able to deadlock against each other.
            //
            // Locks every recipient row this call could go on to write, not only the absorbable
            // rows: a merge can also delete the surviving subject's OWN recipient row when it
            // collides with a higher-ranked absorbed one (see MergeIntoAsync), and that row must be
            // locked up front too, in the same id-ordered pass, or that later delete would be the
            // one place this method takes a lock out of order. The second half of the OR clause is
            // exactly that — the survivor's rows, but only on a send an absorbable row could
            // collide with. With no anonymous row on the address, both halves match nothing and no
            // recipient row is locked at all.
            await dbContext.Database
                .SqlQuery<Guid>($"""
                    SELECT r.id AS "Value"
                    FROM notification_send_recipients r
                    JOIN subscribers s ON s.id = r.subscriber_id
                    WHERE (s.user_sub IS NULL AND s.email_normalised = {email})
                       OR (s.user_sub = {identity.UserSub} AND r.notification_send_id IN (
                             SELECT r2.notification_send_id
                             FROM notification_send_recipients r2
                             JOIN subscribers s2 ON s2.id = r2.subscriber_id
                             WHERE s2.user_sub IS NULL AND s2.email_normalised = {email}))
                    ORDER BY r.id
                    FOR UPDATE OF r
                    """)
                .ToListAsync(cancellationToken);

            // Both candidates are locked, ordered by id, next. Two concurrent sign-ins for the same
            // person — two tabs, or a retry — would otherwise be able to take the two rows in
            // opposite orders and deadlock with each other, or with something else locking the same
            // rows in id order (the suppressions admin lift does).
            var candidates = await dbContext.Subscribers
                .FromSql($"""
                    SELECT * FROM subscribers
                    WHERE user_sub = {identity.UserSub} OR email_normalised = {email}
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            var mine = candidates.FirstOrDefault(s => s.UserSub == identity.UserSub);

            // A "Blocked" row is the bare row an erasure leaves when the person asked never to be
            // contacted again. It is never claimed or merged: either would move its suppression
            // onto an account row, or delete the row that makes the suppressions page refuse to
            // lift the block. It stays on its address, so the address stays suppressed for every
            // row on it, the account's own row included.
            var byAddress = candidates
                .Where(s => s.EmailNormalised == email && s.UserSub is null && s.Origin != "Blocked")
                .ToList();

            // Case 4 — two DfE Sign-in accounts on one address. Not merged: two accounts are two
            // accounts, and guessing which one somebody meant would silently move their
            // subscriptions. Tolerated rather than asserted away, because a global unique index on
            // the address would turn this identity-provider quirk into a failed sign-in. Send-time
            // de-duplication by address is the backstop.
            var otherSignedIn = candidates
                .Any(s => s.UserSub is not null && s.UserSub != identity.UserSub && s.EmailNormalised == email);

            if (mine is null && byAddress.Count == 0)
            {
                outcome = ReconcileOutcome.NothingToDo;
                return;
            }

            if (mine is null)
            {
                // Case 1 — claim. An anonymous row already holds this address and no row exists for
                // this subject, so the row becomes theirs.
                //
                // For capabilities, attaching the subject adds nothing: whoever holds that mailbox
                // already holds the preferences and unsubscribe links we emailed to it. But a claim
                // does more. The signed-in preferences page then shows the row's names and the pages
                // and lists it follows, the row's earlier preferences links are revoked, and an
                // unconfirmed row becomes confirmed. So this relies on the sign-in provider giving
                // only an address that its owner has proved. DfE Sign-in does: it gives only the
                // address that the person's organisation assigned to them.
                var claimed = byAddress[0];
                claimed.UserSub = identity.UserSub;

                // A distinct action, so the trail shows a claim and not only the blanket update.
                // It holds ids only: the address and the subject stay out of the payload. The
                // person's own subject is the actor.
                dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Subscriber",
                    EntityId = claimed.Id.ToString(),
                    Action = "ClaimSubscriber",
                    NewValues = JsonSerializer.Serialize(new { subscriberId = claimed.Id }),
                    Timestamp = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                    UserId = identity.UserSub
                });
                await RevokePreferencesLinksAsync(claimed.Id, cancellationToken);
                Refresh(claimed, identity, email);
                outcome = ReconcileOutcome.Claimed;

                // A second anonymous row for the same address should be impossible — there is a
                // partial unique index on it — but if one exists, fold it in rather than leave it.
                // MergeIntoAsync saves on its own, but only when there is one to call; the ordinary,
                // single-row claim above has nothing else to run, so it must save for itself here.
                foreach (var extra in byAddress.Skip(1))
                    await MergeIntoAsync(extra, claimed, identity.UserSub, cancellationToken);

                await dbContext.SaveChangesAsync(cancellationToken);
                return;
            }

            // A confirm link proves only the mailbox it was emailed to. Once the row moves to a new
            // address, a click in the old mailbox must not act for the new one.
            if (mine.EmailNormalised != email)
                await RevokeConfirmLinksAsync(mine.Id, cancellationToken);

            Refresh(mine, identity, email);
            outcome = ReconcileOutcome.Refreshed;

            // Case 3 — merge. This subject already has a row, and an anonymous row holds the
            // address too, so the anonymous one is folded in and deleted.
            foreach (var orphan in byAddress)
            {
                if (orphan.Id == mine.Id) continue;
                await MergeIntoAsync(orphan, mine, identity.UserSub, cancellationToken);
                outcome = ReconcileOutcome.Merged;
            }

            if (otherSignedIn)
            {
                // Logged without the address: an operator needs to know the pair exists, and does
                // not need it written into the log.
                logger.LogWarning(
                    "Two subscriber rows with different DfE Sign-in subjects share one address; " +
                    "they have been left as they are. Subscriber {SubscriberId} was refreshed.",
                    mine.Id);
                outcome = ReconcileOutcome.AmbiguousLeftAlone;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return outcome;
    }

    // A preferences link opens the page of a subscriber with no DfE Sign-in account. Once the row
    // belongs to an account, the signed-in settings page replaces it, so the links stop working.
    private async Task RevokePreferencesLinksAsync(Guid subscriberId, CancellationToken cancellationToken)
    {
        var scope = nameof(SubscriberTokenScope.ManagePreferences);
        var links = await dbContext.SubscriberTokens
            .Where(t => t.SubscriberId == subscriberId && t.Scope == scope && t.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var link in links) link.RevokedAtUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    }

    private async Task RevokeConfirmLinksAsync(Guid subscriberId, CancellationToken cancellationToken)
    {
        var scope = nameof(SubscriberTokenScope.ConfirmAddress);
        var links = await dbContext.SubscriberTokens
            .Where(t => t.SubscriberId == subscriberId && t.Scope == scope
                && t.RevokedAtUtc == null && t.UsedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var link in links)
        {
            link.RevokedAtUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            link.PendingFirstName = null;
            link.PendingLastName = null;
            link.PendingSourcePageNodeId = null;
        }
    }

    private void Refresh(Subscriber subscriber, SubscriberIdentity identity, string email)
    {
        // The suppression sits on the address, not the person: a sign-in that moves this row onto
        // a different address is not evidence the old mailbox recovered, but it is evidence the
        // new one is not known-bad, so this row's own pause is lifted rather than carried onto an
        // address that never bounced. Audited the same way an admin's own lift is — no address in
        // it — with the person's own subject as the actor, since nobody else took this action.
        //
        // Reason-aware: a manual turn-off is not evidence about any address, old or new — someone
        // asked not to be emailed, and that asks stays true regardless of what address they sign
        // in with next. Only the two bounce-derived reasons are lifted by an address move.
        var isBounceReason = subscriber.SuppressionReason is
            SuppressionReasons.PermanentFailure or SuppressionReasons.RepeatedTemporaryFailure;

        if (subscriber.SuppressedAtUtc is not null && subscriber.EmailNormalised != email && isBounceReason)
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "Subscriber",
                EntityId = subscriber.Id.ToString(),
                Action = "Unsuppress",
                OldValues = JsonSerializer.Serialize(
                    new { reason = subscriber.SuppressionReason, suppressedAtUtc = subscriber.SuppressedAtUtc }),
                Timestamp = now,
                UserId = identity.UserSub
            });
            subscriber.SuppressedAtUtc = null;
            subscriber.SuppressionReason = null;
            subscriber.SuppressionClearedAtUtc = now;
        }

        subscriber.EmailNormalised = email;
        // Only a fully successful claims enrichment reaches here (see ReconcileAsync's caller): a
        // failed or partial enrichment aborts the sign-in before reconciliation, so a blank field
        // means the organisation genuinely has none, not that the claim was unavailable.
        SubscriberSnapshot.Apply(subscriber, identity, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);

        // Signing in proves the address as well as any confirmation click would, so a row that was
        // waiting on a double opt-in becomes usable here.
        subscriber.ConfirmedAtUtc ??= (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    }

    // Moves everything off the absorbed row and deletes it.
    private async Task MergeIntoAsync(
        Subscriber absorbed, Subscriber survivor, string? actorUserSub, CancellationToken cancellationToken)
    {
        // The absorbed row's duplicate subscriptions are about to be deleted below. That is one
        // person becoming one row, not anybody leaving, so the subscription ledger's triggers must
        // record these deletions as a merge rather than as unsubscribes. Transaction-local
        // (is_local = true): the setting is cleared automatically at commit or rollback, so it
        // cannot leak onto a pooled connection reused for someone else's request. Always reached
        // from inside ExecuteInTransactionAsync's lambda in ReconcileAsync, so the connection is
        // already pinned to an open transaction here.
        await dbContext.Database.ExecuteSqlRawAsync(
            "SELECT set_config('cpd.subscription_change_source', 'merge', true)", cancellationToken);

        var existingPages = await dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == survivor.Id)
            .ToDictionaryAsync(s => s.PageNodeId, s => s.Id, cancellationToken);

        var movingPages = await dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == absorbed.Id)
            .ToListAsync(cancellationToken);

        foreach (var page in movingPages)
        {
            // A duplicate would violate the unique index; the survivor already follows it, so the
            // absorbed row's copy is simply dropped.
            if (existingPages.TryGetValue(page.PageNodeId, out var survivorFollowId))
            {
                // Changes this row was waiting to hear about move to the follow that stays. Where
                // the survivor already waits on the same send, the unique index would refuse the
                // move, and one item is all that is needed, so the absorbed copy goes with its
                // follow.
                await dbContext.NotificationDigestItems
                    .Where(i => i.PageSubscriptionId == page.Id
                        && !dbContext.NotificationDigestItems.Any(o =>
                            o.PageSubscriptionId == survivorFollowId && o.NotificationSendId == i.NotificationSendId))
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.PageSubscriptionId, survivorFollowId), cancellationToken);
                dbContext.PageSubscriptions.Remove(page);
            }
            else
                page.SubscriberId = survivor.Id;
        }

        // IgnoreQueryFilters on both: a membership of a deleted list is hidden but still a row, and
        // moving a second one onto the survivor would break the one-row-per-list rule.
        var existingLists = await dbContext.ListSubscriptions.IgnoreQueryFilters()
            .Where(s => s.SubscriberId == survivor.Id)
            .Select(s => s.MailingListId)
            .ToListAsync(cancellationToken);

        var movingLists = await dbContext.ListSubscriptions.IgnoreQueryFilters()
            .Where(s => s.SubscriberId == absorbed.Id)
            .ToListAsync(cancellationToken);

        foreach (var list in movingLists)
        {
            if (existingLists.Contains(list.MailingListId))
                dbContext.ListSubscriptions.Remove(list);
            else
                list.SubscriberId = survivor.Id;
        }

        // Tokens are re-pointed, never revoked. The unsubscribe links from the absorbed row are
        // already sitting in somebody's inbox, and a dead List-Unsubscribe is precisely what GOV.UK
        // Notify's terms permit them to stop a service over.
        var tokens = await dbContext.SubscriberTokens
            .Where(t => t.SubscriberId == absorbed.Id)
            .ToListAsync(cancellationToken);

        foreach (var token in tokens)
        {
            token.SubscriberId = survivor.Id;

            // A preferences link was for somebody with no account. On the survivor it would show
            // and change a signed-in account's subscriptions, so it stops working instead.
            if (token.Scope == nameof(SubscriberTokenScope.ManagePreferences))
                token.RevokedAtUtc ??= (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        }

        // Send history is re-pointed too, for the same reason: a recipient row is a real email
        // that genuinely went out (or is still due to), and cascade-deleting one with the row it's
        // on would retroactively shrink the survivor's "Emails sent" figure and the delivery mix on
        // the stats dashboard for something that already happened, or silently drop a mailbox from
        // a send still in flight. The one collision is a send both rows already have a recipient
        // row on: whichever row carries no delivery evidence (a duplicate-address placeholder) is
        // the one dropped; between two real rows, a settled outcome (a genuine Skipped, or a
        // Failed attempt) is kept over one still Pending, and Sending or Sent over any other
        // outcome — the row that best answers "did this person get the email" survives, re-pointed
        // onto the survivor if it was the absorbed row's copy.
        var existingSendRecipients = await dbContext.NotificationSendRecipients
            .Where(r => r.SubscriberId == survivor.Id)
            .ToDictionaryAsync(r => r.NotificationSendId, cancellationToken);

        var movingRecipients = await dbContext.NotificationSendRecipients
            .Where(r => r.SubscriberId == absorbed.Id)
            .ToListAsync(cancellationToken);

        foreach (var recipient in movingRecipients)
        {
            if (existingSendRecipients.TryGetValue(recipient.NotificationSendId, out var survivorsCopy))
            {
                if (KeepsRecipientOverSurvivorsCopy(recipient, survivorsCopy, survivor.EmailNormalised))
                {
                    await KeepDigestItemsAsync(survivorsCopy, recipient, cancellationToken);
                    dbContext.NotificationSendRecipients.Remove(survivorsCopy);
                    recipient.SubscriberId = survivor.Id;
                }
                else
                {
                    await KeepDigestItemsAsync(recipient, survivorsCopy, cancellationToken);
                    dbContext.NotificationSendRecipients.Remove(recipient);
                }
            }
            else
            {
                recipient.SubscriberId = survivor.Id;
            }
        }

        // Suppression is kept if either side had it. Someone whose address hard-bounced must not
        // become mailable again by signing in. Audited explicitly — this can run straight after
        // Refresh lifted the survivor's own suppression in the same transaction (its old address
        // wasn't known-bad, but the address it just moved to is), and without an audit of its own
        // here the trail would end on that lift, wrongly implying the row is mailable again.
        if (absorbed.SuppressedAtUtc is not null && survivor.SuppressedAtUtc is null)
        {
            survivor.SuppressedAtUtc = absorbed.SuppressedAtUtc;
            survivor.SuppressionReason = absorbed.SuppressionReason;

            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "Subscriber",
                EntityId = survivor.Id.ToString(),
                Action = "Suppress",
                NewValues = JsonSerializer.Serialize(
                    new { reason = survivor.SuppressionReason, mergedFromSubscriberId = absorbed.Id }),
                Timestamp = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                UserId = actorUserSub
            });
        }

        // The later boundary wins, whichever side it came from — it is the more recent evidence
        // that an admin vouched for the address, and the earlier one is a rule that no longer
        // reflects the current mailbox.
        if (absorbed.SuppressionClearedAtUtc is { } absorbedCleared
            && (survivor.SuppressionClearedAtUtc is null || absorbedCleared > survivor.SuppressionClearedAtUtc))
        {
            survivor.SuppressionClearedAtUtc = absorbedCleared;
        }

        // One person may have chosen a summary on either row. Keep the choice with fewer emails.
        survivor.DigestCadence = DigestCadence.LessFrequent(survivor.DigestCadence, absorbed.DigestCadence);

        dbContext.Subscribers.Remove(absorbed);

        logger.LogInformation(
            "Merged subscriber {AbsorbedId} into {SurvivorId}: {Pages} page and {Lists} list " +
            "subscriptions considered, {Tokens} token(s) re-pointed.",
            absorbed.Id, survivor.Id, movingPages.Count, movingLists.Count, tokens.Count);

        await dbContext.SaveChangesAsync(cancellationToken);

        // The ledger of joins and leaves is re-pointed as well. It has no foreign key, so the row
        // delete above would leave it silently orphaned, and the unsubscribe-rate statistics join
        // events to send recipients on subscriber id: an unsubscribe made anonymously would stop
        // counting against the sends that person received once they signed in. It runs after the
        // save: the save deletes the absorbed row's duplicate subscriptions, and their delete
        // triggers write events that carry the absorbed row's id too.
        await dbContext.SubscriptionEvents
            .Where(e => e.SubscriberId == absorbed.Id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(e => e.SubscriberId, survivor.Id), cancellationToken);
    }

    // A summary's recipient row holds the changes gathered for it, and deleting the row deletes
    // them. Before one of two colliding rows goes, its changes move to the row that stays while
    // that row still waits to be sent. Once that row has gone (or will never go), they are set
    // free instead, so the next summary gathers them.
    private async Task KeepDigestItemsAsync(
        NotificationSendRecipient dropped, NotificationSendRecipient kept, CancellationToken cancellationToken)
    {
        // A row that has gone out, or may have, already delivered its changes. They go with it:
        // setting them free would send them again in the next summary.
        if (dropped.Status is "Sent" or "Sending"
            || (dropped.Status == "Failed"
                && (dropped.NotifyMessageId is not null || dropped.UnconfirmedClientReference is not null)))
            return;

        Guid? target = kept.Status == "Pending" ? kept.Id : null;
        await dbContext.NotificationDigestItems
            .Where(i => i.DigestRecipientId == dropped.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.DigestRecipientId, target), cancellationToken);
    }


    // How well a recipient row answers "did this person get the email", for choosing which of two
    // colliding rows on the same send survives a merge. A duplicate-address placeholder carries no
    // delivery evidence at all; a settled outcome (a genuine Skipped, or a Failed attempt) beats a
    // row still Pending; and Sending is ranked with Sent, since a row a worker is handing to Notify
    // right now may already have gone out.
    private static int RecipientRowRank(NotificationSendRecipient row) => row switch
    {
        { Status: "Skipped", SkipReason: "DuplicateAddress" } => 0,
        { Status: "Pending" } => 1,
        { Status: "Skipped" } => 2,
        { Status: "Failed" } => 3,
        { Status: "Sending" or "Sent" } => 4,
        _ => 1
    };

    // Rank alone ties Sending and Sent, and a plain "higher rank wins" comparison keeps whichever
    // side happens to be passed as the survivor's copy on a tie — which can be a Sent row over one
    // still Sending. Deleting an in-flight Sending row leaves the worker's later MarkSentAsync
    // updating nothing, so a genuine tie is broken towards whichever row is Sending: it may already
    // have gone out, and only it is still being actively worked by something that will write to it.
    private static bool KeepsRecipientOverSurvivorsCopy(
        NotificationSendRecipient recipient, NotificationSendRecipient survivorsCopy, string survivorsAddress)
    {
        var recipientRank = RecipientRowRank(recipient);
        var survivorsRank = RecipientRowRank(survivorsCopy);
        if (recipientRank != survivorsRank) return recipientRank > survivorsRank;

        if (recipient.Status == "Sending" && survivorsCopy.Status != "Sending") return true;
        if (survivorsCopy.Status == "Sending" && recipient.Status != "Sending") return false;

        // Two summaries still waiting: the survivor's copy may be for the address the person has
        // just left, and the sender would skip it as AddressChanged. Keep the one for the new address.
        if (recipient.Status == "Pending" && survivorsCopy.Status == "Pending")
            return recipient.SentToEmail == survivorsAddress && survivorsCopy.SentToEmail != survivorsAddress;

        return false;
    }
}
