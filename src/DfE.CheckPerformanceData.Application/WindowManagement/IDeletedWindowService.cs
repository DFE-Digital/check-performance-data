namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <summary>
/// Reads and restores windows that an admin deleted with <see cref="IDeleteWindowService"/>.
/// This is the only service that can see a deleted window.
/// </summary>
public interface IDeletedWindowService
{
    /// <summary>Every deleted window, the most recently deleted first.</summary>
    Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken);

    /// <summary>True when a window with this id exists and is deleted.</summary>
    Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// Clears <c>DeletedAt</c> and <c>DeletedBy</c> on the window. Changes no other row. Returns
    /// the window's title, or null when no deleted window has that id.
    /// </summary>
    Task<string?> RestoreAsync(Guid windowId, CancellationToken cancellationToken);
}

/// <summary>The database half of <see cref="IDeletedWindowService"/>.</summary>
public interface IDeletedWindowRepository
{
    Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken);

    Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken);

    Task<string?> RestoreAsync(Guid windowId, CancellationToken cancellationToken);
}

/// <summary>One row on the Deleted windows page.</summary>
/// <param name="DeletedAt">UTC instant of the delete.</param>
/// <param name="DeletedBy">The email address of the admin who deleted the window.</param>
public sealed record DeletedWindowDto(Guid Id, string Title, DateTime DeletedAt, string DeletedBy);
