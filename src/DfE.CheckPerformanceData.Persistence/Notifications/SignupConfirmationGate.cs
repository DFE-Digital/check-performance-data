using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Checks a queued sign-up confirmation again just before it is sent. The email can wait in the
/// queue while an admin erases the address (and its tokens), keeps it blocked, or while the link is
/// revoked, used or expired. Sending then would mail an address that must not be mailed, and would
/// write a new email log row for it.
/// </summary>
public sealed class SignupConfirmationGate(IPortalDbContext dbContext) : ISignupConfirmationGate
{
    private static readonly string ConfirmScope = SubscriberTokenScope.ConfirmAddress.ToString();

    public async Task<bool> IsStillWantedAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var live = await dbContext.SubscriberTokens.AsNoTracking().AnyAsync(
            t => t.TokenHash == email.TokenHash
                && t.Scope == ConfirmScope
                && t.UsedAtUtc == null
                && t.RevokedAtUtc == null
                && t.ExpiresAtUtc != null && t.ExpiresAtUtc > now,
            cancellationToken);
        if (!live) return false;

        return !await AddressSuppression.IsSuppressedAsync(dbContext, email.Email, cancellationToken);
    }
}
