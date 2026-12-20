using System.Globalization;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The checks a resend from the email log must pass, in order: the address is not suppressed, an
/// email from the outbox goes only to a person who still wants it (as the outbox decides before it
/// sends), and the admin has allowance left under the test-send limits. A resend lets an admin
/// choose the email, so it shares the test-send limiter keys: switching between the forms cannot
/// double anybody's allowance.
/// </summary>
public sealed class EmailResendGuard(
    IPortalDbContext dbContext, TestSendRateLimits rateLimits, IRecipientHasher hasher,
    ICurrentUserService currentUser, TimeProvider? timeProvider = null) : IEmailResendGuard
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    // What the check took for each entry, so a resend that sends nothing can give it back. The guard
    // is scoped to one request, so this holds the entries of that request only.
    private readonly Dictionary<Guid, TestSendAllowance> taken = [];

    public async Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        var address = EmailAddressNormaliser.Normalise(entry.Recipient);

        if (await AddressSuppression.IsSuppressedAsync(dbContext, address, ct))
        {
            return "This address is suppressed, so nothing can be sent to it.";
        }

        if (await NoLongerWantedAsync(entry, address, ct) is { } unwanted)
        {
            return unwanted;
        }

        if (await SendStillHoldsAddressAsync(entry, address, ct))
        {
            return "The outbox still holds this email for this address: it is waiting, being sent or already sent. " +
                   "Wait for it to finish, then resend only if it failed.";
        }

        // Fail closed: without a user id there is no allowance of this admin's own to spend.
        var userId = currentUser.UserId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return "Your sign-in has no user id, so the email cannot be resent.";
        }

        // Keyed on the mailbox, so aliases of one inbox share one address allowance.
        var hash = await hasher.HashAsync(EmailAddressNormaliser.MailboxKey(address), ct);
        var allowance = await rateLimits.AcquireAsync(userId, isSelf: false, hash, ct);
        if (allowance.Refusal is { } refusal)
        {
            return "You have reached the limit on test and resent emails. Try again after " +
                   refusal.ResetsAtUtc.ToString("HH:mm 'UTC on' d MMMM yyyy", CultureInfo.InvariantCulture) + ".";
        }

        taken[entry.Id] = allowance;
        return null;
    }

    public async Task GiveBackAsync(EmailLogEntryView entry)
    {
        if (taken.Remove(entry.Id, out var allowance))
        {
            await rateLimits.GiveBackAsync(allowance);
        }
    }

    // The send's row is changed only while it is still Failed. A retry that queued it again since
    // the guard ran wins, and the outbox asks Notify before it sends a row with a stored reference.
    public async Task<bool> RecordResentAsync(
        EmailLogEntryView entry, string notifyMessageId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return false;
        var address = EmailAddressNormaliser.Normalise(entry.Recipient);

        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            var changed = await dbContext.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId && r.Status == "Failed"
                            && r.Subscriber != null && r.Subscriber.EmailNormalised == address)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Sent")
                    .SetProperty(r => r.NotifyMessageId, notifyMessageId)
                    .SetProperty(r => r.SentAtUtc, clock.GetUtcNow().UtcDateTime)
                    .SetProperty(r => r.LastError, (string?)null)
                    .SetProperty(r => r.UnconfirmedClientReference, (string?)null)
                    .SetProperty(r => r.Mocked, false), ct);
            if (changed == 0) return false;

            // The delivery reconciler may have finished with the send. It is due again, so the
            // resend's bounce is recorded and suppresses the address like any other.
            await dbContext.NotificationSends
                .Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.DeliveryReconciledAtUtc, (DateTime?)null)
                    .SetProperty(s => s.DeliveryNextCheckAtUtc, (DateTime?)null), ct);
            return true;
        }, ct);
    }

    // A failed resend that may have reached Notify: the send's failed row keeps the send id as its
    // reference, so the outbox asks Notify before it sends that row again. Only a row that is still
    // Failed and holds no reference changes.
    public async Task<bool> RecordMayHaveGoneAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return false;
        var address = EmailAddressNormaliser.Normalise(entry.Recipient);
        var reference = sendId.ToString();

        var changed = await dbContext.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.Status == "Failed"
                        && r.UnconfirmedClientReference == null
                        && r.Subscriber != null && r.Subscriber.EmailNormalised == address)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UnconfirmedClientReference, reference), ct);
        return changed > 0;
    }

    // An email from the outbox carries its send id as its client reference. A stopped send wants
    // none of its emails sent again. Otherwise the send's kind says who still wants the email, by the rule the outbox uses before it sends:
    //   - a list welcome: a confirmed row on the address is on the list, and the list is not deleted;
    //   - a daily or weekly summary: a confirmed row on the address still follows a page of this
    //     summary, and still gets summaries at this frequency;
    //   - a page-change email: a confirmed row on the address follows the page.
    // Null when the row names no send, or the send is gone. The log masks the token in an
    // unsubscribe link, so the link cannot name the page or list. IEmailLinkRenewer finds the
    // page of a welcome email or a confirmation's sign-up, and refuses one that is no longer wanted.
    private async Task<string?> NoLongerWantedAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return null;

        var send = await dbContext.NotificationSends.AsNoTracking()
            .Where(s => s.Id == sendId)
            .Select(s => new { s.Kind, s.PageNodeId, s.MailingListId, s.CancelledAtUtc })
            .FirstOrDefaultAsync(ct);
        if (send is null) return null;

        // "Retry failed" refuses a stopped send, so the log must not be a way round the stop.
        if (send.CancelledAtUtc is not null)
        {
            return "This email's send was stopped, so it is not sent again.";
        }

        if (send.MailingListId is { } listId)
        {
            return await OnListAsync(address, listId, ct)
                ? null
                : "This person is no longer on the mailing list this email is about.";
        }

        if (NotificationSendKinds.SummaryCadence(send.Kind) is { } cadence)
        {
            return await StillGetsSummaryAsync(address, sendId, cadence, ct)
                ? null
                : $"This person no longer gets a {cadence.ToLowerInvariant()} summary of the pages in this email.";
        }

        if (send.PageNodeId is { } pageId && !await FollowsAsync(address, pageId, ct))
        {
            return "This person no longer follows the page this email is about.";
        }

        return null;
    }

    // The list is read through its soft-delete filter: a deleted list has no email to send.
    private async Task<bool> OnListAsync(string address, Guid listId, CancellationToken ct) =>
        await dbContext.MailingLists.AsNoTracking().AnyAsync(l => l.Id == listId, ct)
        && await dbContext.ListSubscriptions.AsNoTracking()
            .Where(m => m.MailingListId == listId)
            .AnyAsync(StillSubscribed.ListMemberOn(address), ct);

    // The summary's page changes stay on the follows that wanted them, and an unfollow deletes
    // them, as the outbox reads them when it builds the summary. A follow of a confirmed row on
    // the address must still hold one of them, and that row must still get summaries this often.
    private Task<bool> StillGetsSummaryAsync(string address, Guid sendId, string cadence, CancellationToken ct) =>
        dbContext.NotificationDigestItems.AsNoTracking()
            .Where(i => i.DigestRecipient != null && i.DigestRecipient.NotificationSendId == sendId)
            .Select(i => i.PageSubscription)
            .Where(StillSubscribed.PageFollowOn(address))
            .AnyAsync(p => p.Subscriber.DigestCadence == cadence, ct);

    // A log row whose client reference is a send id came from that send. While the send's own row
    // for this address is Pending, Sending or Sent, the outbox owns the email, so a resend would
    // deliver it twice. A Failed or Skipped row is not owned by anyone, so a resend may go.
    private async Task<bool> SendStillHoldsAddressAsync(EmailLogEntryView entry, string address, CancellationToken ct)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return false;

        string[] live = ["Pending", "Sending", "Sent"];
        return await dbContext.NotificationSendRecipients.AsNoTracking()
            .AnyAsync(r => r.NotificationSendId == sendId && live.Contains(r.Status)
                           && r.Subscriber != null && r.Subscriber.EmailNormalised == address, ct);
    }

    // The outbox's own test: a confirmed row on the address follows the page.
    private Task<bool> FollowsAsync(string address, Guid pageId, CancellationToken ct) =>
        dbContext.PageSubscriptions.AsNoTracking()
            .Where(s => s.PageNodeId == pageId)
            .AnyAsync(StillSubscribed.PageFollowOn(address), ct);
}
