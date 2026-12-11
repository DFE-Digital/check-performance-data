using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

/// <summary>
/// Records the cache key of the current sign-in session of each user. The record's cache key
/// holds a hash of the user id and its value is encrypted, so the cache table shows neither.
/// </summary>
internal sealed class UserSessionIndex(IDistributedCache cache, IDataProtector protector)
{
    internal const string KeyPrefix = "auth-current:";

    /// <summary>
    /// Returns the recorded session key of the user, or null when there is no record that this
    /// build can read.
    /// </summary>
    public async Task<string?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        var bytes = await cache.GetAsync(CacheKeyFor(userId), cancellationToken);
        if (bytes is null or { Length: 0 }) return null;

        try
        {
            return Encoding.UTF8.GetString(protector.Unprotect(bytes));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Records the session key as the current one of the user, with the given expiry.</summary>
    public Task RecordAsync(
        string userId, string sessionKey, DistributedCacheEntryOptions expiry,
        CancellationToken cancellationToken) =>
        cache.SetAsync(
            CacheKeyFor(userId),
            protector.Protect(Encoding.UTF8.GetBytes(sessionKey)),
            expiry,
            cancellationToken);

    internal static string CacheKeyFor(string userId) =>
        KeyPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)));
}
