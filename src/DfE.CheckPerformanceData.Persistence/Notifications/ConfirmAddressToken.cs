using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one way to make a confirm link for a sign-up that is not confirmed. A sign-up request and a
/// resend from the email log both use it, so the two links follow the same rules.
/// </summary>
internal static class ConfirmAddressToken
{
    /// <summary>
    /// A new <see cref="SubscriberTokenScope.ConfirmAddress"/> token for the subscriber and the list
    /// or page. It expires after <paramref name="lifetime"/>. It keeps the names that the person
    /// typed with the request, so the confirm page can show them. Other confirm tokens stay live.
    /// </summary>
    public static async Task<string> MintAsync(
        IPortalDbContext dbContext, ISubscriberTokenService tokens, DateTime now, TimeSpan lifetime,
        Guid subscriberId, Guid? mailingListId, Guid? pageNodeId, SubscriberNames names,
        CancellationToken cancellationToken, Guid? sourcePageNodeId = null)
    {
        var token = await tokens.MintAsync(
            subscriberId, SubscriberTokenScope.ConfirmAddress,
            pageNodeId: pageNodeId, mailingListId: mailingListId, cancellationToken: cancellationToken);

        // Names ride on the token, not the subscriber row, until the click proves the address. See
        // the comment on the pending columns of the SubscriberToken entity.
        var hash = SubscriberTokenService.HashForLookup(token)!;
        var row = await dbContext.SubscriberTokens.SingleAsync(t => t.TokenHash == hash, cancellationToken);
        row.ExpiresAtUtc = now.Add(lifetime);
        row.PendingFirstName = names.First;
        row.PendingLastName = names.Last;
        row.PendingSourcePageNodeId = sourcePageNodeId;
        await dbContext.SaveChangesAsync(cancellationToken);
        return token;
    }

    /// <summary>
    /// Revokes the confirm link with this hash when no email holds it, and drops the names parked on
    /// it. A used link is left alone.
    /// </summary>
    public static Task RevokeUnsentAsync(
        IPortalDbContext dbContext, string tokenHash, DateTime now, CancellationToken cancellationToken) =>
        dbContext.SubscriberTokens
            .Where(t => t.TokenHash == tokenHash
                && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress)
                && t.UsedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedAtUtc, t => t.RevokedAtUtc ?? now)
                .SetProperty(t => t.PendingFirstName, (string?)null)
                .SetProperty(t => t.PendingLastName, (string?)null)
                .SetProperty(t => t.PendingSourcePageNodeId, (Guid?)null), cancellationToken);
}
