using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Repositories;

/// <inheritdoc cref="IDeletedWindowRepository"/>
/// <remarks>
/// The query filter on <c>CheckingWindow</c> hides a deleted window from every other query. This
/// repository must see deleted windows, so each query here calls <c>IgnoreQueryFilters</c>. Only
/// this repository (the Deleted windows page, restore and the deleted-window check) may do that.
/// Each query reads the CheckingWindows table only, so no child row leaks past its own filter.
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

    public Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken) =>
        dbContext.CheckingWindows
            .IgnoreQueryFilters() // Tells a deleted window from a missing one: see the class remarks.
            .AnyAsync(w => w.Id == windowId && w.DeletedAt != null, cancellationToken);

    public async Task<string?> RestoreAsync(Guid windowId, CancellationToken cancellationToken)
    {
        var window = await dbContext.CheckingWindows
            .IgnoreQueryFilters() // Restores a deleted window: see the class remarks.
            .SingleOrDefaultAsync(w => w.Id == windowId && w.DeletedAt != null, cancellationToken);
        if (window is null)
            return null;

        // Only the window changes. Its child rows were never changed by the delete, so they show
        // again when the window does. Tracked, so SaveChangesAsync writes the audit entry.
        window.DeletedAt = null;
        window.DeletedBy = null;
        await dbContext.SaveChangesAsync(cancellationToken);
        return window.Title;
    }
}
