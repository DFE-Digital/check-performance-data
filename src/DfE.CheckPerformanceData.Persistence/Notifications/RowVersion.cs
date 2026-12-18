using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The row version of an admin-edited row is the Postgres system column xmin, which changes on every
// update of the row. The column is a shadow property, so entities carry no version field. A form
// holds the version it loaded. A save sets it as the original value, so EF adds WHERE xmin = @v to
// the UPDATE or DELETE and the check and the write are one statement.
internal static class RowVersion
{
    public const string Column = "xmin";

    // Makes the next save of this entity fail when the row changed since the form loaded.
    // A null version means no check, for code that did not start from a form.
    public static void Expect(IPortalDbContext db, object entity, uint? expected)
    {
        if (expected is null) return;
        db.ChangeTracker.Entries().First(e => ReferenceEquals(e.Entity, entity))
            .Property(Column).OriginalValue = expected.Value;
    }

    // The version a form should carry back for a tracked entity.
    public static uint Of(IPortalDbContext db, object entity) =>
        db.ChangeTracker.Entries().FirstOrDefault(e => ReferenceEquals(e.Entity, entity))?.Property(Column).CurrentValue is uint v ? v : 0;

    // Saves, and reports a changed row as the exception the controller shows.
    public static async Task SaveAsync(IPortalDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new ConcurrencyConflictException();
        }
    }
}
