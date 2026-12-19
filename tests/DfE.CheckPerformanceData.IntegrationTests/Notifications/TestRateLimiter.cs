using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A rate limiter for tests, keyed by a fixed HMAC key. The real hosts take the key from
/// RecipientHashKeyStore; a constant key gives the same behaviour without the key store.
/// </summary>
internal static class TestRateLimiter
{
    public static readonly byte[] Key = Encoding.UTF8.GetBytes("integration-test-rate-limit-key");

    public static PostgresRateLimiter For(IPortalDbContext ctx, TimeProvider? clock = null) =>
        new(ctx, new FixedKeyHasher(), clock);

    public static string HashOf(string key) =>
        Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(key)));

    private sealed class FixedKeyHasher : IRecipientHasher
    {
        public Task<string> HashAsync(string normalisedAddress, CancellationToken cancellationToken = default) =>
            Task.FromResult(HashOf(normalisedAddress));
    }
}
