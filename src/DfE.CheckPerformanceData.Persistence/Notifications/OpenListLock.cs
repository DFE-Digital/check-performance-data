using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The lock a new membership takes on its mailing list before the insert. A join or a confirm
/// reads the list, then inserts the membership. The insert's foreign key check does not wait for
/// a delete or a close, because a plain UPDATE of the list row takes a lock that a key-share lock
/// does not conflict with. So without this lock a membership could commit on a list that was
/// deleted (where the query filter hides it) or closed just before.
/// </summary>
internal static class OpenListLock
{
    /// <summary>
    /// Takes FOR SHARE on the list row and checks again, in the same statement, that the list is
    /// open and not deleted. A delete or a close in flight is waited for, and its result is seen.
    /// Null means the list can no longer take a member. Otherwise the answer is the list's name
    /// setting as it is under the lock, because an admin can change it while a join waits, and the
    /// caller must check the names against that setting and not the one it read earlier. Call it
    /// inside the transaction that inserts the membership: the lock lasts until that transaction
    /// ends.
    /// </summary>
    public static async Task<NameCollection?> TakeAsync(
        IPortalDbContext db, Guid listId, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT name_collection AS "Value" FROM mailing_lists
            WHERE id = {listId} AND is_active AND deleted_at_utc IS NULL
            FOR SHARE
            """).ToListAsync(cancellationToken);
        return rows.Count > 0 ? Enum.Parse<NameCollection>(rows[0]) : null;
    }
}
