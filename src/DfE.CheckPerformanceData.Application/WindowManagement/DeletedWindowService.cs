using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;

namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <inheritdoc cref="IDeletedWindowService"/>
public sealed class DeletedWindowService(
    IDeletedWindowRepository repository,
    IRequestBlobClient requestBlobClient,
    IQueueService queueService,
    IWindowBlobStorage blobStorage,
    IWindowRepository windows,
    ICheckingExerciseService checkingExercises) : IDeletedWindowService
{
    public Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken) =>
        repository.ListAsync(cancellationToken);

    public Task<DeletedWindowDto?> FindAsync(Guid windowId, CancellationToken cancellationToken) =>
        repository.FindAsync(windowId, cancellationToken);

    public Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken) =>
        repository.IsDeletedAsync(windowId, cancellationToken);

    public async Task<RestoredWindow?> RestoreAsync(Guid windowId, CancellationToken cancellationToken)
    {
        if (await repository.FindAsync(windowId, cancellationToken) is null)
            return null;

        // Read every document before the transaction. Submit saves a document for each request,
        // so a missing one is a fault. It stops the restore before any change.
        var messages = new List<(string Queue, RequestDocument Document)>();
        foreach (var request in await repository.GetRequestsToResendAsync(windowId, cancellationToken))
        {
            var document = await requestBlobClient.GetRequestAsync(windowId, request.ReferenceNumber)
                ?? throw new InvalidOperationException(
                    $"No saved request document for Reference={request.ReferenceNumber}; window {windowId} cannot be restored.");
            messages.Add((QueueName(request.Queue), document));
        }

        // The restore and the messages commit together. A second message for a request that is
        // still on the queue does no harm: each consumer changes a row only once.
        var title = await repository.RestoreAsync(windowId, async () =>
        {
            foreach (var (queue, document) in messages)
                await queueService.EnqueueAsync(queue, document, cancellationToken);
        }, cancellationToken);
        if (title is null)
            return null;

        // Read after the restore: the query filter hides the window before it.
        var window = await windows.GetByIdAsync(windowId, cancellationToken);
        var hasEndedExercise = window is not null && window.Exercises
            .Any(e => e.ExerciseType is not null && checkingExercises.HasClosed(e));
        return new RestoredWindow(title, hasEndedExercise);
    }

    public async Task<bool> PurgeAsync(Guid windowId, CancellationToken cancellationToken)
    {
        // The rows go first. If the container delete then fails, what is left is a container that
        // nothing points at, and a new window never reuses the id.
        if (!await repository.PurgeAsync(windowId, cancellationToken))
            return false;

        await blobStorage.DeleteWindowContainerAsync(windowId, cancellationToken);
        return true;
    }

    private static string QueueName(ResendQueue queue) => queue switch
    {
        ResendQueue.RulesEngine => QueueOptions.RulesEngineQueue,
        ResendQueue.Zendesk => QueueOptions.ZendeskQueue,
        _ => throw new ArgumentOutOfRangeException(nameof(queue), queue, null)
    };
}
