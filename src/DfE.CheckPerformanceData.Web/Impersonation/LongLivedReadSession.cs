using Microsoft.AspNetCore.Http;
using System.Diagnostics.CodeAnalysis;

namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// The session of a request marked <see cref="LongLivedReadResponseAttribute"/>. It reads the inner
/// session and refuses each call that changes it, because the request does not hold the session lock.
/// </summary>
public sealed class LongLivedReadSession(ISession inner) : ISession
{
    private const string Refusal =
        "A long-lived read response cannot change the session, because it does not hold the session lock.";

    /// <inheritdoc cref="ISession.IsAvailable" />
    public bool IsAvailable => inner.IsAvailable;

    /// <inheritdoc cref="ISession.Id" />
    public string Id => inner.Id;

    /// <inheritdoc cref="ISession.Keys" />
    public IEnumerable<string> Keys => inner.Keys;

    /// <inheritdoc cref="ISession.LoadAsync(CancellationToken)" />
    public Task LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

    /// <inheritdoc cref="ISession.CommitAsync(CancellationToken)" />
    public Task CommitAsync(CancellationToken cancellationToken = default) => inner.CommitAsync(cancellationToken);

    /// <inheritdoc cref="ISession.TryGetValue(string, out byte[])" />
    public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value) => inner.TryGetValue(key, out value);

    /// <inheritdoc cref="ISession.Set(string, byte[])" />
    public void Set(string key, byte[] value) => throw new InvalidOperationException(Refusal);

    /// <inheritdoc cref="ISession.Remove(string)" />
    public void Remove(string key)
    {
        if (inner.TryGetValue(key, out _)) throw new InvalidOperationException(Refusal);
    }

    /// <inheritdoc cref="ISession.Clear" />
    public void Clear()
    {
        if (inner.Keys.Any()) throw new InvalidOperationException(Refusal);
    }
}
