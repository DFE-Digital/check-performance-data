using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Checks a queued sign-up confirmation again just before it is sent. The email can wait in the
/// queue while an admin erases the address (and its tokens), keeps it blocked, or while the link is
/// revoked, used or expired. Sending then would mail an address that must not be mailed, and would
/// write a new email log row for it. After the send, the gate records on the token whether the
/// email went, so a lost email never stops a repeat request from sending a fresh link.
/// </summary>
public sealed class SignupConfirmationGate(IPortalDbContext dbContext, TimeProvider? clock = null)
    : ISignupConfirmationGate
{
    private static readonly string ConfirmScope = SubscriberTokenScope.ConfirmAddress.ToString();

    public async Task<bool> IsStillWantedAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var live = await dbContext.SubscriberTokens.AsNoTracking().AnyAsync(
            t => t.TokenHash == email.TokenHash
                && t.Scope == ConfirmScope
                && t.UsedAtUtc == null
                && t.RevokedAtUtc == null
                && t.ExpiresAtUtc != null && t.ExpiresAtUtc > now
                // Minted for the address the row still has. A row that moved to another address
                // since leaves the link with the old mailbox, which must not be mailed it.
                && dbContext.Subscribers.Any(s => s.Id == t.SubscriberId && s.EmailNormalised == t.EmailNormalised),
            cancellationToken);
        if (!live) return false;

        return !await AddressSuppression.IsSuppressedAsync(dbContext, email.Email, cancellationToken);
    }

    public Task RecordSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return dbContext.SubscriberTokens
            .Where(t => t.TokenHash == email.TokenHash && t.Scope == ConfirmScope)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailedAtUtc, now), cancellationToken);
    }

    public Task RecordNotSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return dbContext.SubscriberTokens
            .Where(t => t.TokenHash == email.TokenHash && t.Scope == ConfirmScope)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.EmailFailedAtUtc, now), cancellationToken);
    }
}
