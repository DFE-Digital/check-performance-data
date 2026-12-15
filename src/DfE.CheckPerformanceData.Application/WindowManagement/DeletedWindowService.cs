namespace DfE.CheckPerformanceData.Application.WindowManagement;

/// <inheritdoc cref="IDeletedWindowService"/>
public sealed class DeletedWindowService(IDeletedWindowRepository repository) : IDeletedWindowService
{
    public Task<IReadOnlyList<DeletedWindowDto>> ListAsync(CancellationToken cancellationToken) =>
        repository.ListAsync(cancellationToken);

    public Task<bool> IsDeletedAsync(Guid windowId, CancellationToken cancellationToken) =>
        repository.IsDeletedAsync(windowId, cancellationToken);

    public Task<string?> RestoreAsync(Guid windowId, CancellationToken cancellationToken) =>
        repository.RestoreAsync(windowId, cancellationToken);
}
