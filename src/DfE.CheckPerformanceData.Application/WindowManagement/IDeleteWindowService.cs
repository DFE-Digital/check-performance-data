namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <summary>
/// Deletes a checking window. The delete is a soft delete: it marks the window as deleted and
/// keeps every row and blob. Schools and admins no longer see the window, its exercises or its
/// requests. An admin can restore the window from Deleted windows (<see cref="IDeletedWindowService"/>).
/// </summary>
public interface IDeleteWindowService
{
    /// <summary>
    /// What a delete would hide, without hiding it. A count, not a reservation: a school can
    /// submit a request between the preview and the press, and the delete hides that one too.
    /// </summary>
    Task<DeleteWindowPreview> PreviewAsync(Guid windowId, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the window as deleted by the signed-in admin: their email address, or their DfE
    /// Sign-in user id when the sign-in gave no email address. Refuses while a data egress run of
    /// the window is preprocessing or transferring: the run's next status change would find no
    /// row, and the run would stay part-way after a restore.
    /// </summary>
    Task<DeleteWindowResult> DeleteAsync(Guid windowId, CancellationToken cancellationToken);
}

/// <summary>The change requests and egress runs made through a window, by what a delete hides.</summary>
public sealed record DeleteWindowPreview
{
    /// <summary>Submitted by a school and not yet sent for processing. A delete stops them being sent.</summary>
    public required int SubmittedNotSent { get; init; }

    /// <summary>Already sent to Zendesk. The tickets stay in Zendesk.</summary>
    public required int SentForProcessing { get; init; }

    /// <summary>In progress or ready to submit.</summary>
    public required int Drafts { get; init; }

    /// <summary>Withdrawn, or cancelled when an exercise closed.</summary>
    public required int WithdrawnOrCancelled { get; init; }

    public required int EgressRuns { get; init; }

    /// <summary>
    /// Data egress runs that are preprocessing or transferring. The window cannot be deleted
    /// until they finish.
    /// </summary>
    public int EgressRunsInProgress { get; init; }

    public bool CanDelete => EgressRunsInProgress == 0;

    public int TotalRequests => SubmittedNotSent + SentForProcessing + Drafts + WithdrawnOrCancelled;

    public bool HasRequests => TotalRequests > 0;
}

/// <summary>The outcome of <see cref="IDeleteWindowService.DeleteAsync"/>.</summary>
public enum DeleteWindowResult
{
    Deleted,

    /// <summary>No window has that id, or the window is already deleted.</summary>
    NotFound,

    /// <summary>A data egress run of the window is preprocessing or transferring. Nothing changed.</summary>
    EgressRunInProgress
}
