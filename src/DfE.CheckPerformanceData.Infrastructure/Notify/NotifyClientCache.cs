using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Holds one (keyHash, client) pair for the whole process. Every scope that resolves a live
/// channel asks this for the client behind whatever key is currently effective; on a different
/// key it builds a new SDK client under a lock and replaces the old one, so a key change never
/// piles up clients and every caller shares one client (and its HttpClient) per key. The hash is
/// SHA-256, kept only in memory and used only to compare "is this the same key as last time" —
/// never logged, never persisted.
/// </summary>
public sealed class NotifyClientCache
{
    // The hash and the client it belongs to, held as one immutable pair so a reader can never see
    // one key's hash next to another key's client — which two separately-written fields could,
    // for the instant between the writer updating one and updating the other. Replaced clients
    // are not disposed: an in-flight caller may still be holding one when it's swapped out.
    private sealed record Entry(string KeyHash, NotifyEmailClient Client);

    private readonly INotifyClientFactory _factory;
    private readonly Lock _gate = new();
    private volatile Entry? _current;

    public NotifyClientCache(INotifyClientFactory factory)
    {
        _factory = factory;
    }

    public NotifyEmailClient GetOrCreate(string apiKey)
    {
        var hash = Hash(apiKey);

        // Fast path: no lock needed when nothing has changed, which is every call after the first
        // on a process whose key never changes. Reading _current once and matching against that
        // one reference is what keeps this atomic — there is no second field whose write can lag
        // behind the first.
        if (_current is { } cached && cached.KeyHash == hash) return cached.Client;

        lock (_gate)
        {
            if (_current is { } cachedAfterLock && cachedAfterLock.KeyHash == hash) return cachedAfterLock.Client;

            var client = new NotifyEmailClient(_factory.Create(apiKey));
            _current = new Entry(hash, client);
            return client;
        }
    }

    private static string Hash(string apiKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));
}
