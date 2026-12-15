using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Repositories;

/// <inheritdoc cref="IWindowDeletionRepository"/>
public sealed class WindowDeletionRepository(PortalDbContext dbContext) : IWindowDeletionRepository
{
    public async Task<IReadOnlyDictionary<RequestStatus, int>> CountRequestsByStatusAsync(
        Guid windowId, CancellationToken cancellationToken) =>
        await dbContext.ChangeRequests
            .Where(r => r.WindowId == windowId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

    public Task<int> CountSentForProcessingAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.ChangeRequests.CountAsync(r => r.WindowId == windowId
            && r.Status == RequestStatus.Submitted
            && (r.ProcessingStatus == ProcessingStatus.TicketQueued
                || r.ProcessingStatus == ProcessingStatus.TicketCreating
                || r.ProcessingStatus == ProcessingStatus.TicketCreated), cancellationToken);

    public Task<int> CountEgressRunsAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.EgressRuns.CountAsync(r => r.WindowId == windowId, cancellationToken);

    public Task<int> CountEgressRunsInProgressAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.EgressRuns.CountAsync(r => r.WindowId == windowId
            && (r.Status == EgressRunStatus.Preprocessing || r.Status == EgressRunStatus.Transferring), cancellationToken);

    public async Task<bool> SoftDeleteAsync(
        Guid windowId, DateTime deletedAtUtc, string deletedBy, CancellationToken cancellationToken)
    {
        // The query filter hides a window that is already deleted, so a second delete finds
        // nothing and changes nothing. The first delete's time and admin stay on the row.
        var window = await dbContext.CheckingWindows
            .SingleOrDefaultAsync(w => w.Id == windowId, cancellationToken);
        if (window is null)
            return false;

        // Only the window changes. The query filter on each child table hides its rows, so a
        // restore needs only to clear these two columns. Tracked, so SaveChangesAsync writes the
        // audit entry (an Update row on CheckingWindow).
        window.DeletedAt = deletedAtUtc;
        window.DeletedBy = deletedBy;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }
}
