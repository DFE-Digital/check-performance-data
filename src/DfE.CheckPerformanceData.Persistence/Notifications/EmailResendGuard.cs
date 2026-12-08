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
    private const string UnsubscribePath = "/notifications/unsubscribe/";

    public async Task<string?> RefuseAsync(EmailLogEntryView entry, CancellationToken ct = default)
    {
        var address = entry.Recipient.Trim().ToLowerInvariant();

        if (await AddressSuppression.IsSuppressedAsync(dbContext, address, ct))
        {
            return "This address is suppressed, so nothing can be sent to it.";
        }

        if (await PageOfAsync(entry, ct) is { } pageId && !await FollowsAsync(address, pageId, ct))
        {
            return "This person no longer follows the page this email is about.";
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
    // its client reference), or else the page its unsubscribe link names (a welcome email). Null
    // for an email about no page, such as a sign-up confirmation or a journey email.
    private async Task<Guid?> PageOfAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (Guid.TryParse(entry.ClientReference, out var sendId))
        {
            var fromSend = await dbContext.NotificationSends.AsNoTracking()
                .Where(s => s.Id == sendId)
                .Select(s => s.PageNodeId)
                .FirstOrDefaultAsync(ct);
            if (fromSend is not null) return fromSend;
        }

        var url = entry.UnsubscribeUrl;
        var at = url?.IndexOf(UnsubscribePath, StringComparison.Ordinal) ?? -1;
        if (at < 0) return null;

        var hash = SubscriberTokenService.HashForLookup(url![(at + UnsubscribePath.Length)..]);
        if (hash is null) return null;

        return await dbContext.SubscriberTokens.AsNoTracking()
            .Where(t => t.TokenHash == hash)
            .Select(t => t.PageNodeId)
            .FirstOrDefaultAsync(ct);
    }

    // Any subscriber row on the address counts: two accounts can share one mailbox.
    private Task<bool> FollowsAsync(string address, Guid pageId, CancellationToken ct) =>
        dbContext.PageSubscriptions.AsNoTracking()
            .AnyAsync(s => s.PageNodeId == pageId && s.Subscriber.EmailNormalised == address, ct);
}
