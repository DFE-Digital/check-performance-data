using System.Linq.Expressions;
using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one test, in LINQ, that an address still wants email about a page or a mailing list: a
/// subscriber row on the address has confirmed, and that row follows the page or is on the list.
/// Any row on the address counts, because two
/// accounts can share one mailbox. An unconfirmed row does not count, and an erased row is gone.
/// The outbox makes the same test in SQL (the "StillFollowing" column of
/// <c>NotificationOutbox.SendTimeChecks</c>), because its claim is one raw statement. A parity test
/// keeps the two the same.
/// </summary>
internal static class StillSubscribed
{
    /// <summary>A follow row of a confirmed subscriber on this address. Filter the page first.</summary>
    public static Expression<Func<PageSubscription, bool>> PageFollowOn(string emailNormalised) =>
        p => p.Subscriber.EmailNormalised == emailNormalised && p.Subscriber.ConfirmedAtUtc != null;

    /// <summary>A list membership of a confirmed subscriber on this address. Filter the list first.</summary>
    public static Expression<Func<ListSubscription, bool>> ListMemberOn(string emailNormalised) =>
        m => m.Subscriber.EmailNormalised == emailNormalised && m.Subscriber.ConfirmedAtUtc != null;
}
