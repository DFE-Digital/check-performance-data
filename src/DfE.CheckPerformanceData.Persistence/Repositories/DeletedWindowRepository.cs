using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Repositories;

/// <inheritdoc cref="IDeletedWindowRepository"/>
/// <remarks>
/// The query filter on <c>CheckingWindow</c> hides a deleted window from every other query. This
/// repository must see deleted windows, so each query here calls <c>IgnoreQueryFilters</c>. Only
/// this repository (the Deleted windows page, restore, purge and the deleted-window check) may do
/// that. Each query names the window id and checks that the window is deleted, so no row of a
/// window that is not deleted is read or changed here.
/// </remarks>
public sealed class DeletedWindowRepository(PortalDbContext dbContext) : IDeletedWindowRepository
{
    public async Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken) =>
        await dbContext.CheckingWindows
            .IgnoreQueryFilters() // Lists deleted windows: see the class remarks.
            .AsNoTracking()
            .Where(w => w.DeletedAt != null)
            .OrderByDescending(w => w.DeletedAt)
            .Select(w => new DeletedWindowDto(w.Id, w.Title, w.DeletedAt!.Value, w.DeletedBy ?? string.Empty))
            .ToListAsync(cancellationToken);

    public Task<DeletedWindowDto?> FindAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.CheckingWindows
            .IgnoreQueryFilters() // Reads one deleted window: see the class remarks.
            .AsNoTracking()
            .Where(w => w.Id == windowId && w.DeletedAt != null)
            .Select(w => new DeletedWindowDto(w.Id, w.Title, w.DeletedAt!.Value, w.DeletedBy ?? string.Empty))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.CheckingWindows
            .IgnoreQueryFilters() // Tells a deleted window from a missing one: see the class remarks.
            .AnyAsync(w => w.Id == windowId && w.DeletedAt != null, cancellationToken);

    public async Task<IReadOnlyList<RequestToResend>> GetRequestsToResendAsync(
        Guid windowId, CancellationToken cancellationToken)
    {
        // Submitted and with no ticket. An undecided amendment goes back to the Rules Engine. A
        // request that is queued for its ticket goes back to Zendesk. A request in TicketCreating
        // is left alone: a ticket may exist, and only the DLQ can say so.
        var rows = await dbContext.ChangeRequests
            .IgnoreQueryFilters() // Reads the requests of a deleted window: see the class remarks.
            .AsNoTracking()
            .Where(r => r.WindowId == windowId
                && r.Window!.DeletedAt != null
                && r.Status == RequestStatus.Submitted
                && r.CrmId == null
                && ((r.RequestType == RequestType.Amendment && r.ProcessingStatus == null)
                    || r.ProcessingStatus == ProcessingStatus.TicketQueued))
            // First come, first sent, as the close sweep does. Id breaks a tie.
            .OrderBy(r => r.Submitted)
            .ThenBy(r => r.Id)
            .Select(r => new { r.ReferenceNumber, r.ProcessingStatus })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new RequestToResend(
                r.ReferenceNumber,
                r.ProcessingStatus == ProcessingStatus.TicketQueued ? ResendQueue.Zendesk : ResendQueue.RulesEngine))
            .ToList();
    }

    public Task<string?> RestoreAsync(Guid windowId, Func<Task> inSameTransaction, CancellationToken cancellationToken) =>
        dbContext.ExecuteInTransactionAsync<string?>(async () =>
        {
            // The retry strategy can run this delegate again. A queue message or an audit row that
            // the failed attempt added is still tracked and would be saved twice. Forget them.
            dbContext.ChangeTracker.Clear();

            // Lock first, so that a restore and a permanent delete of one window cannot interleave.
            if (!await LockDeletedWindowAsync(windowId, cancellationToken))
                return null;

            var window = await dbContext.CheckingWindows
                .IgnoreQueryFilters() // Restores a deleted window: see the class remarks.
                .SingleAsync(w => w.Id == windowId, cancellationToken);

            // Only the window changes. Its child rows were never changed by the delete, so they
            // show again when the window does. Tracked, so SaveChangesAsync writes the audit entry.
            window.DeletedAt = null;
            window.DeletedBy = null;
            await dbContext.SaveChangesAsync(cancellationToken);

            await inSameTransaction();
            return window.Title;
        }, cancellationToken);

    public Task<bool> PurgeAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.ExecuteInTransactionAsync(async () =>
        {
            // The retry strategy can run this delegate again. Forget the audit row of a failed attempt.
            dbContext.ChangeTracker.Clear();

            // Only a deleted window can be purged. Lock it first: a restore that commits after this
            // read must not be deleted. A restore that is already in progress holds the lock, so
            // this waits for it and then finds the window not deleted. Every query below ignores the
            // filters, because the filters hide each row of a deleted window: see the class remarks.
            if (!await LockDeletedWindowAsync(windowId, cancellationToken))
                return false;

            var window = await dbContext.CheckingWindows
                .IgnoreQueryFilters()
                .SingleAsync(w => w.Id == windowId, cancellationToken);

            // Both keys to the window are ON DELETE RESTRICT, so these rows go by hand, before the
            // window. Bulk deletes: a window can hold thousands of requests, and each one is not
            // an audit record of its own. The window's delete below is.
            await dbContext.ChangeRequests
                .IgnoreQueryFilters()
                .Where(r => r.WindowId == windowId)
                .ExecuteDeleteAsync(cancellationToken);

            // An egress run's outputs and learner rows cascade from the run.
            await dbContext.EgressRuns
                .IgnoreQueryFilters()
                .Where(r => r.WindowId == windowId)
                .ExecuteDeleteAsync(cancellationToken);

            // An exercise's pointer to the exercise it replaces is also RESTRICT, and RESTRICT is
            // checked row by row inside the cascade. So a window that holds a replaced exercise and
            // its replacement cannot cascade until the pointer is cleared. Matched on the target,
            // not on the window, so a pointer from any other window is cleared too.
            var exerciseIds = dbContext.CheckingExercises
                .IgnoreQueryFilters()
                .Where(e => e.CheckingWindowId == windowId)
                .Select(e => e.Id);
            await dbContext.CheckingExercises
                .IgnoreQueryFilters()
                .Where(e => e.ReplacesCheckingExerciseId != null
                            && exerciseIds.Contains(e.ReplacesCheckingExerciseId.Value))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(e => e.ReplacesCheckingExerciseId, (Guid?)null),
                    cancellationToken);

            // Tracked, so SaveChangesAsync writes the audit entry. Exercises, datasets, releases,
            // extensions and sample schools cascade in the database.
            dbContext.CheckingWindows.Remove(window);
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    // Takes a row lock on the window until the transaction ends, with an UPDATE that changes no
    // value. True when the window exists and is deleted. Not tracked, so it writes no audit row.
    private async Task<bool> LockDeletedWindowAsync(Guid windowId, CancellationToken cancellationToken) =>
        await dbContext.CheckingWindows
            .IgnoreQueryFilters() // Locks a deleted window: see the class remarks.
            .Where(w => w.Id == windowId && w.DeletedAt != null)
            .ExecuteUpdateAsync(u => u.SetProperty(w => w.DeletedAt, w => w.DeletedAt), cancellationToken) == 1;
}
