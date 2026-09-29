using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyApiKeyFormatTests
{
    private static string ValidKey(string name = "my-service") =>
        $"{name}-{Guid.NewGuid()}-{Guid.NewGuid()}";

    [Fact]
    public void Valid_IsAccepted()
    {
        Assert.True(NotifyApiKeyFormat.TryParse(ValidKey(), out var parts));
        Assert.NotNull(parts);
    }

    [Fact]
    public void Valid_WithSurroundingWhitespace_IsTrimmedAndAccepted()
    {
        Assert.True(NotifyApiKeyFormat.TryParse($"  {ValidKey()}  \t", out var parts));
        Assert.NotNull(parts);
    }

    [Fact]
    public void Blank_IsRejected()
    {
        Assert.False(NotifyApiKeyFormat.TryParse("   ", out _));
    }

    [Fact]
    public void Null_IsRejected()
    {
        Assert.False(NotifyApiKeyFormat.TryParse(null, out _));
    }

    [Fact]
    public void OneCharacterShortOfTheMinimum_IsRejected()
    {
        var atMinimum = $"-{Guid.NewGuid()}-{Guid.NewGuid()}"; // 74 characters, empty name
        Assert.True(NotifyApiKeyFormat.TryParse(atMinimum, out _));

        var oneShort = atMinimum[1..]; // 73 characters
        Assert.False(NotifyApiKeyFormat.TryParse(oneShort, out _));
    }

    [Fact]
    public void AnInternalSpace_IsRejected()
    {
        var key = ValidKey("my service");
        Assert.False(NotifyApiKeyFormat.TryParse(key, out _));
    }

    [Fact]
    public void ANonGuidServiceIdAndSecret_IsRejected()
    {
        // The Notify SDK's constructor doesn't check these substrings, but every authenticated
        // call it makes with a key like this fails (NotifyApiKeyFormatSdkContractTests proves it
        // against the real SDK), so accepting it here would let an admin save a key that can
        // never actually send.
        var key = $"my-service-{new string('a', 36)}-{new string('b', 36)}";

        Assert.False(NotifyApiKeyFormat.TryParse(key, out _));
    }

    [Fact]
    public void AGuidShapedServiceIdWithANonGuidSecret_IsRejected()
    {
        var key = $"my-service-{Guid.NewGuid()}-{new string('b', 36)}";

        Assert.False(NotifyApiKeyFormat.TryParse(key, out _));
    }

    [Fact]
    public void ANonGuidServiceIdWithAGuidShapedSecret_IsRejected()
    {
        var key = $"my-service-{new string('a', 36)}-{Guid.NewGuid()}";

        Assert.False(NotifyApiKeyFormat.TryParse(key, out _));
    }

    [Fact]
    public void AnEmptyName_IsStillAccepted()
    {
        // At exactly the minimum length (74 characters: a leading dash, then serviceId-secret)
        // the name is empty — the SDK accepts this too.
        var key = $"-{Guid.NewGuid()}-{Guid.NewGuid()}";

        Assert.True(NotifyApiKeyFormat.TryParse(key, out var parts));
        Assert.Equal(string.Empty, parts!.Name);
    }

    [Fact]
    public void ANameWithHyphens_IsKeptWhole()
    {
        var key = ValidKey("my-really-long-service-name");

        Assert.True(NotifyApiKeyFormat.TryParse(key, out var parts));
        Assert.Equal("my-really-long-service-name", parts!.Name);
    }

    [Fact]
    public void Parts_ExposeNameAndLast4_NeverTheSecret()
    {
        var secret = Guid.NewGuid().ToString();
        var key = $"my-service-{Guid.NewGuid()}-{secret}";

        Assert.True(NotifyApiKeyFormat.TryParse(key, out var parts));
        Assert.Equal("my-service", parts!.Name);
        Assert.Equal(secret[^4..], parts.Last4);

        // NotifyApiKeyParts has no member that could reconstruct the secret.
        var members = typeof(NotifyApiKeyParts).GetProperties().Select(p => p.Name).ToList();
        Assert.Equal(["Name", "ServiceId", "Last4"], members);
    }
}
