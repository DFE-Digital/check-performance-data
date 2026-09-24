using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The unit of suppression is the address, not any one subscriber row. A bounce is recorded against
// whichever row happened to be on the send that resolved it, but a second DfE Sign-in account, a
// re-addressed row, or the anonymous row an open signup or a fresh enqueue would otherwise write to
// all share the same mailbox and must all stop being mailed together. Every place that decides
// whether an address may be contacted — the enqueue filter, the claim, the editor's recipient count
// and open signup — reads this one definition rather than each re-deriving it from a row's own flag.
internal static class AddressSuppression
{
    public static IQueryable<string> SuppressedEmails(IPortalDbContext dbContext) =>
        dbContext.Subscribers
            .Where(s => s.SuppressedAtUtc != null)
            .Select(s => s.EmailNormalised)
            .Distinct();

    public static Task<bool> IsSuppressedAsync(
        IPortalDbContext dbContext, string emailNormalised, CancellationToken cancellationToken = default) =>
        SuppressedEmails(dbContext).ContainsAsync(emailNormalised, cancellationToken);
}
