using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// HMAC-SHA256 rather than a plain hash: a dictionary of common addresses would let a plain SHA-256
// of a recipient be reversed, which defeats the point of hashing it in the first place. The key is
// a deployment secret so the hash cannot be recomputed without it.
//
// Without a configured key, an unset key means typed-address sends are refused rather than silently
// falling back to something reversible — "send to me" still works, because the admin's own user id
// already identifies that recipient without needing a hash at all. The one exception is a local
// development host (see AllowsDevelopmentHashKey below), which needs no setup of its own.
public sealed class HmacRecipientHasher : IRecipientHasher
{
    // Fixed and committed to the repo on purpose: it exists only so local development tooling needs
    // no setup, and it is never used unless AllowsDevelopmentHashKey says this host is one (see
    // IsAvailable below) — deployed DEV runs Development without that flag, so this key is never
    // live there.
    private const string DevelopmentOnlyFallbackKey = "cpd-local-development-only-recipient-hash-key";

    private static int _loggedUnavailableOnce;

    private readonly byte[] _keyBytes;
    private readonly ILogger<HmacRecipientHasher> _logger;

    public HmacRecipientHasher(
        IOptions<NotificationAbuseSettings> settings,
        NotificationHostEnvironment environment,
        ILogger<HmacRecipientHasher> logger)
    {
        _logger = logger;
        var configured = settings.Value.RecipientHashKey;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            IsAvailable = true;
            _keyBytes = Encoding.UTF8.GetBytes(configured);
        }
        else if (environment.AllowsDevelopmentHashKey)
        {
            IsAvailable = true;
            _keyBytes = Encoding.UTF8.GetBytes(DevelopmentOnlyFallbackKey);
        }
        else
        {
            IsAvailable = false;
            _keyBytes = [];

            if (Interlocked.CompareExchange(ref _loggedUnavailableOnce, 1, 0) == 0)
            {
                _logger.LogError(
                    "NotificationAbuse:RecipientHashKey is not set in {Environment}, so a test email " +
                    "cannot be sent to a typed address. Sending to yourself is unaffected.",
                    environment.Name);
            }
        }
    }

    public bool IsAvailable { get; }

    public string? Hash(string normalisedAddress) =>
        IsAvailable
            ? Convert.ToHexString(HMACSHA256.HashData(_keyBytes, Encoding.UTF8.GetBytes(normalisedAddress)))
            : null;
}
