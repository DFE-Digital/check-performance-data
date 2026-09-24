using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class HmacRecipientHasherTests
{
    private static HmacRecipientHasher Sut(string? key, NotificationHostEnvironment env) =>
        new(
            Options.Create(new NotificationAbuseSettings { RecipientHashKey = key }),
            env,
            NullLogger<HmacRecipientHasher>.Instance);

    [Fact]
    public void Hash_IsDeterministic_ForSameKeyAndAddress()
    {
        var sut = Sut("test-key", new NotificationHostEnvironment("QA", false));

        Assert.Equal(sut.Hash("jane@example.com"), sut.Hash("jane@example.com"));
    }

    [Fact]
    public void Hash_DiffersAcrossKeys()
    {
        var a = Sut("key-a", new NotificationHostEnvironment("QA", false));
        var b = Sut("key-b", new NotificationHostEnvironment("QA", false));

        Assert.NotEqual(a.Hash("jane@example.com"), b.Hash("jane@example.com"));
    }

    [Fact]
    public void Hash_IsNotPlainSha256OfTheAddress()
    {
        var sut = Sut("test-key", new NotificationHostEnvironment("QA", false));
        var plainSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("jane@example.com")));

        Assert.NotEqual(plainSha256, sut.Hash("jane@example.com"));
    }

    [Fact]
    public void Hash_NeverContainsTheAddress()
    {
        var sut = Sut("test-key", new NotificationHostEnvironment("QA", false));

        Assert.DoesNotContain("jane", sut.Hash("jane@example.com")!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unset_InDevelopment_IsAvailable_UsingFallback()
    {
        var sut = Sut(null, new NotificationHostEnvironment("Development", true, true));

        Assert.True(sut.IsAvailable);
        Assert.NotNull(sut.Hash("jane@example.com"));
    }

    [Fact]
    public void Unset_InDevelopmentWithoutLocalDevTools_IsUnavailable()
    {
        // Deployed DEV runs ASPNETCORE_ENVIRONMENT=Development but does not set Dev:ToolsEnabled, so
        // the fallback key — committed to a public repo — must not be live there.
        var sut = Sut(null, new NotificationHostEnvironment("Development", true, false));

        Assert.False(sut.IsAvailable);
        Assert.Null(sut.Hash("jane@example.com"));
    }

    [Fact]
    public void Unset_OutsideDevelopment_IsUnavailable_AndHashReturnsNull()
    {
        var production = Sut(null, new NotificationHostEnvironment("Production", false));
        var qa = Sut(null, new NotificationHostEnvironment("QA", false));

        Assert.False(production.IsAvailable);
        Assert.Null(production.Hash("jane@example.com"));
        Assert.False(qa.IsAvailable);
        Assert.Null(qa.Hash("jane@example.com"));
    }

    [Fact]
    public void Set_OutsideDevelopment_IsAvailable()
    {
        var sut = Sut("real-key", new NotificationHostEnvironment("Production", false));

        Assert.True(sut.IsAvailable);
        Assert.NotNull(sut.Hash("jane@example.com"));
    }
}
