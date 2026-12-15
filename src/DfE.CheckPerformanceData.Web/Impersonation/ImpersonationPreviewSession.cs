using Microsoft.AspNetCore.Http;
using System.Diagnostics.CodeAnalysis;

namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// Routes journey state keys to the impersonation preview store while preserving the normal
/// session for unrelated session data.
/// </summary>
public sealed class ImpersonationPreviewSession(ISession inner, IImpersonationPreviewStore previewStore) : ISession
{
    private const string RequestStatePrefix = "request_";
    private static readonly string[] OtherPreviewKeys = ["SelectedWindowId", "SelectedWindowType"];

    public bool IsAvailable => inner.IsAvailable;
    public string Id => inner.Id;

    public IEnumerable<string> Keys => inner.Keys
        .Concat(previewStore.GetKeys().Where(IsPreviewKey))
        .Distinct(StringComparer.Ordinal);

    public void Clear()
    {
        inner.Clear();
        previewStore.Clear();
    }

    public Task LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

    public Task CommitAsync(CancellationToken cancellationToken = default) => inner.CommitAsync(cancellationToken);

    public void Remove(string key)
    {
        if (IsPreviewKey(key)) previewStore.Remove(key);
        else inner.Remove(key);
    }

    public void Set(string key, byte[] value)
    {
        if (IsPreviewKey(key)) previewStore.Set(key, value);
        else inner.Set(key, value);
    }

    public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value)
    {
        if (IsPreviewKey(key)) return previewStore.TryGet(key, out value);
        return inner.TryGetValue(key, out value);
    }

    private static bool IsPreviewKey(string key) =>
        key.StartsWith(RequestStatePrefix, StringComparison.Ordinal)
        || OtherPreviewKeys.Contains(key, StringComparer.Ordinal);
}
