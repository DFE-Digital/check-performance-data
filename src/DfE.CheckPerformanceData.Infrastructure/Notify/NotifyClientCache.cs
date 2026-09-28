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
    private readonly INotifyClientFactory _factory;
    private readonly Lock _gate = new();
    private string? _currentKeyHash;
    private NotifyEmailClient? _currentClient;

    public NotifyClientCache(INotifyClientFactory factory)
    {
        _factory = factory;
    }

    public NotifyEmailClient GetOrCreate(string apiKey)
    {
        var hash = Hash(apiKey);

        // Fast path: no lock needed when nothing has changed, which is every call after the first
        // on a process whose key never changes.
        if (_currentKeyHash == hash && _currentClient is { } cached) return cached;

        lock (_gate)
        {
            if (_currentKeyHash == hash && _currentClient is { } cachedAfterLock) return cachedAfterLock;

            var client = new NotifyEmailClient(_factory.Create(apiKey));
            _currentClient = client;
            _currentKeyHash = hash;
            return client;
        }
    }

    private static string Hash(string apiKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));
}
