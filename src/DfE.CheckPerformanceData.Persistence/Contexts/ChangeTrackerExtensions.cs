using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace DfE.CheckPerformanceData.Persistence.Contexts;

public static class ChangeTrackerExtensions
{
    /// <summary>
    /// Puts the tracker back to what the database holds after a save failed. A failed save writes
    /// nothing, but its changes stay tracked: an added row, a changed row and the automatic audit
    /// row staged for each. Left there, the next save in the same request tries them again, so it
    /// fails the same way or records a write that never happened.
    /// </summary>
    /// <remarks>
    /// An added row is detached. A changed or deleted row gets its original values back and
    /// becomes unchanged. Call it only in the catch of a failed save: every pending change in the
    /// context then belongs to that save.
    /// </remarks>
    public static void RejectPendingChanges(this ChangeTracker tracker)
    {
        foreach (var entry in tracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.State = EntityState.Detached;
                    break;
                case EntityState.Modified:
                case EntityState.Deleted:
                    entry.CurrentValues.SetValues(entry.OriginalValues);
                    entry.State = EntityState.Unchanged;
                    break;
            }
        }
    }
}
