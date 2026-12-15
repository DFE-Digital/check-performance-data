using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <inheritdoc cref="IDeleteWindowService"/>
/// <remarks>
/// The <see cref="TimeProvider"/> only stamps the UTC instant of the delete. It never compares a
/// date with the clock.
/// </remarks>
public sealed class DeleteWindowService(
    IWindowDeletionRepository repository,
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
            EgressRuns = await repository.CountEgressRunsAsync(windowId, cancellationToken)
        };
    }

    public Task<bool> DeleteAsync(Guid windowId, string deletedBy, CancellationToken cancellationToken)
    {
        // Fail closed: a delete must say who did it, or the Deleted windows page cannot.
        ArgumentException.ThrowIfNullOrWhiteSpace(deletedBy);
        return repository.SoftDeleteAsync(windowId, timeProvider.GetUtcNow().UtcDateTime, deletedBy, cancellationToken);
    }
}
