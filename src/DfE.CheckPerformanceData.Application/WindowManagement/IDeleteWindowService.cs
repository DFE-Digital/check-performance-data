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
    /// Marks the window as deleted by <paramref name="deletedBy"/> (the email address of the admin). False
    /// when no window has that id, or the window is already deleted.
    /// </summary>
    Task<bool> DeleteAsync(Guid windowId, string deletedBy, CancellationToken cancellationToken);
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

    public int TotalRequests => SubmittedNotSent + SentForProcessing + Drafts + WithdrawnOrCancelled;

    public bool HasRequests => TotalRequests > 0;
}
