using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// HMAC-SHA256 rather than a plain hash: a dictionary of common addresses would let a plain SHA-256
// of a recipient be reversed, which defeats the point of hashing it in the first place. The key
// comes from RecipientHashKeyStore — generated once, encrypted, shared by both hosts — so this
// hasher itself holds no key material and needs no configuration.
public sealed class HmacRecipientHasher : IRecipientHasher
{
    private readonly IRecipientHashKeyStore _keyStore;

    public HmacRecipientHasher(IRecipientHashKeyStore keyStore)
    {
        _keyStore = keyStore;
    }

    public async Task<string> HashAsync(string normalisedAddress, CancellationToken cancellationToken = default)
    {
        var key = await _keyStore.GetAsync(cancellationToken);
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(normalisedAddress)));
    }
}
