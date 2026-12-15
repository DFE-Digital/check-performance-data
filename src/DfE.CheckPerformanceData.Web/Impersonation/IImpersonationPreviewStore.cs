namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// Holds impersonated journey state outside the school session, in a store that every web replica
/// shares, so a journey written on one replica continues on another.
/// </summary>
/// <remarks>
/// Scoped to one request. The impersonation middleware calls <see cref="LoadAsync"/> after it knows
/// the binding and generation, then <see cref="SaveAsync"/> once before the request ends. Values
/// and evidence stay in the preview store only; they never reach the school session, draft rows,
/// request blobs or evidence blobs.
/// </remarks>
public interface IImpersonationPreviewStore
{
    /// <summary>Loads the preview for this binding and generation. Call before any other member.</summary>
    Task LoadAsync(string binding, string generation, CancellationToken cancellationToken);

    /// <summary>Writes the changes from this request, or removes the preview when it was cleared.</summary>
    Task SaveAsync(CancellationToken cancellationToken);

    bool TryGet(string key, out byte[]? value);
    void Set(string key, byte[] value);
    void Remove(string key);
    IReadOnlyCollection<string> GetKeys();

    /// <summary>Marks every value and evidence entry for removal when the request saves.</summary>
    void Clear();

    /// <summary>Removes the stored preview and its evidence for one generation, on every replica.</summary>
    Task RemoveSessionAsync(string binding, string generation, CancellationToken cancellationToken);

    Task<string> SaveEvidenceAsync(byte[] content, CancellationToken cancellationToken);
    Task<byte[]?> GetEvidenceAsync(string storedName, CancellationToken cancellationToken);
    Task RemoveEvidenceAsync(string storedName, CancellationToken cancellationToken);
}
