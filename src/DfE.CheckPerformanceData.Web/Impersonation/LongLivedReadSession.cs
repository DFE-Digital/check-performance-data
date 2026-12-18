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

    public bool IsAvailable => inner.IsAvailable;
    public string Id => inner.Id;
    public IEnumerable<string> Keys => inner.Keys;

    public Task LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

    public Task CommitAsync(CancellationToken cancellationToken = default) => inner.CommitAsync(cancellationToken);

    public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value) => inner.TryGetValue(key, out value);

    public void Set(string key, byte[] value) => throw new InvalidOperationException(Refusal);

    public void Remove(string key)
    {
        if (inner.TryGetValue(key, out _)) throw new InvalidOperationException(Refusal);
    }

    public void Clear()
    {
        if (inner.Keys.Any()) throw new InvalidOperationException(Refusal);
    }
}
