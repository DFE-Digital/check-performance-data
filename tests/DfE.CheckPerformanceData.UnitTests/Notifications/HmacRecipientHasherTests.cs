using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Persistence.Notifications;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class HmacRecipientHasherTests
{
    private static HmacRecipientHasher Sut(byte[] key)
    {
        var store = Substitute.For<IRecipientHashKeyStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(key));
        return new HmacRecipientHasher(store);
    }

    private static byte[] Key(string seed) => Encoding.UTF8.GetBytes(seed);

    [Fact]
    public async Task SameAddress_SameHash()
    {
        var sut = Sut(Key("test-key"));

        var first = await sut.HashAsync("jane@example.com");
        var second = await sut.HashAsync("jane@example.com");

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task DifferentKey_DifferentHash()
    {
        var a = Sut(Key("key-a"));
        var b = Sut(Key("key-b"));

        Assert.NotEqual(await a.HashAsync("jane@example.com"), await b.HashAsync("jane@example.com"));
    }

    [Fact]
    public async Task NotAPlainSha256()
    {
        var sut = Sut(Key("test-key"));
        var plainSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("jane@example.com")));

        Assert.NotEqual(plainSha256, await sut.HashAsync("jane@example.com"));
    }

    [Fact]
    public async Task NeverContainsTheAddress()
    {
        var sut = Sut(Key("test-key"));

        var hash = await sut.HashAsync("jane@example.com");

        Assert.DoesNotContain("jane", hash, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UsesTheStoredKey_NotAConstant()
    {
        // Two different store keys give different hashes for the same address — proves the key
        // actually comes from the store rather than a hard-coded value inside the hasher.
        var first = Sut(Key("store-key-one"));
        var second = Sut(Key("store-key-two"));

        Assert.NotEqual(await first.HashAsync("jane@example.com"), await second.HashAsync("jane@example.com"));
    }

    [Fact]
    public async Task DifferentAddress_DifferentHash()
    {
        var sut = Sut(Key("test-key"));

        Assert.NotEqual(await sut.HashAsync("jane@example.com"), await sut.HashAsync("john@example.com"));
    }

    // The hash is HMAC-SHA256 of the address under the stored key, as upper-case hex. Computed here
    // with the framework's own HMAC, so a hasher that ignored the address, the key or the digest
    // would not match.
    [Fact]
    public async Task TheHash_IsHmacSha256OfTheAddressUnderTheStoredKey()
    {
        var key = Key("test-key");
        var expected = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("jane@example.com")));

        Assert.Equal(expected, await Sut(key).HashAsync("jane@example.com"));
    }
}
