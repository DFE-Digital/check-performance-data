using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <inheritdoc cref="IDeleteWindowService"/>
/// <remarks>
/// The <see cref="TimeProvider"/> only stamps the UTC instant of the delete. It never compares a
/// date with the clock.
/// </remarks>
public sealed class DeleteWindowService(
    IWindowDeletionRepository repository,
    ICurrentUserService currentUser,
    TimeProvider timeProvider) : IDeleteWindowService
{
    public async Task<DeleteWindowPreview> PreviewAsync(Guid windowId, CancellationToken cancellationToken)
    {
        var byStatus = await repository.CountRequestsByStatusAsync(windowId, cancellationToken);
        int Count(params RequestStatus[] statuses) => statuses.Sum(s => byStatus.GetValueOrDefault(s));
        // A submitted request's Status stays Submitted. Whether it has gone to Zendesk is its
        // ProcessingStatus, which the repository counts separately.
        var sent = await repository.CountSentForProcessingAsync(windowId, cancellationToken);

        return new DeleteWindowPreview
        {
            SubmittedNotSent = Count(RequestStatus.Submitted) - sent,
            SentForProcessing = sent,
            Drafts = Count(RequestStatus.InProgress, RequestStatus.ReadyToSubmit),
            WithdrawnOrCancelled = Count(RequestStatus.Withdrawn, RequestStatus.NotSubmitted),
            EgressRuns = await repository.CountEgressRunsAsync(windowId, cancellationToken),
            EgressRunsInProgress = await repository.CountEgressRunsInProgressAsync(windowId, cancellationToken)
        };
    }

    public async Task<DeleteWindowResult> DeleteAsync(Guid windowId, CancellationToken cancellationToken)
    {
        // The email address is easier to read on the Deleted windows page. Some sign-ins give no
        // email address, so the user id stands in. Fail closed: a delete must say who did it.
        var deletedBy = string.IsNullOrWhiteSpace(currentUser.Email) ? currentUser.UserId : currentUser.Email;
        ArgumentException.ThrowIfNullOrWhiteSpace(deletedBy);

        // Checked here as well as on the confirm page: a run can start after the page is drawn.
        if (await repository.CountEgressRunsInProgressAsync(windowId, cancellationToken) > 0)
            return DeleteWindowResult.EgressRunInProgress;

        return await repository.SoftDeleteAsync(windowId, timeProvider.GetUtcNow().UtcDateTime, deletedBy, cancellationToken)
            ? DeleteWindowResult.Deleted
            : DeleteWindowResult.NotFound;
    }
}
