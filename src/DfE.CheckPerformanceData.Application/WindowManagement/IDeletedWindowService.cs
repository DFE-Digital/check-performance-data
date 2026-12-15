namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <summary>
/// Reads, restores and permanently deletes windows that an admin deleted with
/// <see cref="IDeleteWindowService"/>. This is the only service that can see a deleted window.
/// </summary>
public interface IDeletedWindowService
{
    /// <summary>Every deleted window, the most recently deleted first.</summary>
    Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One deleted window. Null when no deleted window has this id.</summary>
    Task<DeletedWindowDto?> FindAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>True when a window with this id exists and is deleted.</summary>
    Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// Clears <c>DeletedAt</c> and <c>DeletedBy</c> on the window. Changes no other row. Null when
    /// no deleted window has that id.
    /// </summary>
    /// <remarks>
    /// While the window was deleted, the worker completed its queue messages and sent nothing. So
    /// the restore puts each submitted request that has no ticket on its queue again, in the same
    /// transaction. An undecided amendment goes to the Rules Engine. A request that is queued for
    /// its ticket goes to Zendesk. A decided amendment waits for the close sweep, as before.
    ///
    /// The automatic hand-over skips a deleted window, and does not run later than its catch-up
    /// period. So when an exercise has ended, the result says so, and the page tells the admin to
    /// send its requests by hand.
    /// </remarks>
    Task<RestoredWindow?> RestoreAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// Permanently deletes a deleted window: every row that belongs to it, then its blob
    /// container. False when no deleted window has that id. A window that is not deleted cannot
    /// be purged. Irreversible.
    /// </summary>
    Task<bool> PurgeAsync(Guid windowId, CancellationToken cancellationToken);
}

/// <summary>The database half of <see cref="IDeletedWindowService"/>.</summary>
public interface IDeletedWindowRepository
{
    Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One deleted window. Null when no deleted window has this id.</summary>
    Task<DeletedWindowDto?> FindAsync(Guid windowId, CancellationToken cancellationToken);

    Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// The submitted requests of a deleted window that have no ticket and that the restore must
    /// put on a queue again. See <see cref="IDeletedWindowService.RestoreAsync"/>.
    /// </summary>
    Task<IReadOnlyList<RequestToResend>> GetRequestsToResendAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// Clears <c>DeletedAt</c> and <c>DeletedBy</c> on the window, then runs
    /// <paramref name="inSameTransaction"/>, in one transaction. Returns the window's title, or
    /// null when no deleted window has that id (and does not run the work).
    /// </summary>
    Task<string?> RestoreAsync(Guid windowId, Func<Task> inSameTransaction, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a deleted window and every row that belongs to it, in one transaction. False when
    /// no deleted window has that id.
    /// </summary>
    Task<bool> PurgeAsync(Guid windowId, CancellationToken cancellationToken);
}

/// <summary>One row on the Deleted windows page.</summary>
/// <param name="DeletedAt">UTC instant of the delete.</param>
/// <param name="DeletedBy">
/// The email address of the admin who deleted the window, or their DfE Sign-in user id when the
/// sign-in gave no email address.
/// </param>
public sealed record DeletedWindowDto(Guid Id, string Title, DateTime DeletedAt, string DeletedBy);

/// <summary>The queue that a restore puts a request on again.</summary>
public enum ResendQueue
{
    /// <summary>An amendment that the Rules Engine has not decided.</summary>
    RulesEngine,

    /// <summary>A request that is queued for its Zendesk ticket.</summary>
    Zendesk
}

/// <summary>A request that a restore puts on a queue again.</summary>
public sealed record RequestToResend(string ReferenceNumber, ResendQueue Queue);

/// <summary>The result of a restore.</summary>
/// <param name="HasEndedExercise">
/// True when a checking exercise of the window has ended. Its automatic hand-over may not have run
/// while the window was deleted.
/// </param>
public sealed record RestoredWindow(string Title, bool HasEndedExercise);
