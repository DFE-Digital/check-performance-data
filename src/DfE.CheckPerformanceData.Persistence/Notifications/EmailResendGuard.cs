using System.Globalization;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The checks a resend from the email log must pass, in order: the address is not suppressed, a
/// page email goes only to a person who still follows that page, and the admin has allowance left
/// under the test-send limits. A resend lets an admin choose the email, so it shares the test-send
/// limiter keys: switching between the forms cannot double anybody's allowance.
/// </summary>
public sealed class EmailResendGuard(
    IPortalDbContext dbContext, TestSendRateLimits rateLimits, IRecipientHasher hasher,
    ICurrentUserService currentUser) : IEmailResendGuard
{
    public async Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        var address = EmailAddressNormaliser.Normalise(entry.Recipient);

        if (await AddressSuppression.IsSuppressedAsync(dbContext, address, ct))
        {
            return "This address is suppressed, so nothing can be sent to it.";
        }

        if (await PageOfAsync(entry, ct) is { } pageId && !await FollowsAsync(address, pageId, ct))
        {
            return "This person no longer follows the page this email is about.";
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

        var hash = await hasher.HashAsync(address, ct);
        if (await rateLimits.CheckAsync(userId, isSelf: false, hash, ct) is { } refusal)
        {
            return "You have reached the limit on test and resent emails. Try again after " +
                   refusal.ResetsAtUtc.ToString("HH:mm 'UTC on' d MMMM yyyy", CultureInfo.InvariantCulture) + ".";
        }

        return null;
    }

    // The page a row is about: the send it came from (a page-change email carries the send id as
    // its client reference). Null for an email about no page. The log masks the token in an
    // unsubscribe link, so the link cannot name the page. IEmailLinkRenewer finds the page of a
    // welcome email, and refuses it when the person no longer follows that page.
    private async Task<Guid?> PageOfAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (!Guid.TryParse(entry.ClientReference, out var sendId)) return null;

        return await dbContext.NotificationSends.AsNoTracking()
            .Where(s => s.Id == sendId)
            .Select(s => s.PageNodeId)
            .FirstOrDefaultAsync(ct);
    }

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

    // Any subscriber row on the address counts: two accounts can share one mailbox.
    private Task<bool> FollowsAsync(string address, Guid pageId, CancellationToken ct) =>
        dbContext.PageSubscriptions.AsNoTracking()
            .AnyAsync(s => s.PageNodeId == pageId && s.Subscriber.EmailNormalised == address, ct);
}
