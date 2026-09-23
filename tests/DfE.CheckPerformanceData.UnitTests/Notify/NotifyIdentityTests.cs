using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyIdentityTests
{
    private static NotifySettings Settings(string? label = null) => new()
    {
        ApiKey = "key",
        GenericEmailTemplateId = Guid.NewGuid().ToString(),
        ServiceLabel = label
    };

    [Fact]
    public void From_Fake_WithLabel_UsesTheLabel()
    {
        var identity = NotifyIdentity.From(Settings("Local test"), isFake: true);

        Assert.Equal("Local test", identity.ServiceLabel);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void From_Fake_BlankOrWhitespaceLabel_UsesFakeFallback(string? label)
    {
        var identity = NotifyIdentity.From(Settings(label), isFake: true);

        Assert.Equal(NotifyIdentity.UnlabelledFakeLabel, identity.ServiceLabel);
    }

    [Fact]
    public void From_Real_BlankLabel_UsesUnlabelledRealFallback()
    {
        var identity = NotifyIdentity.From(Settings(null), isFake: false);

        Assert.Equal(NotifyIdentity.UnlabelledRealLabel, identity.ServiceLabel);
    }

    [Fact]
    public void From_TrimsTheLabel()
    {
        var identity = NotifyIdentity.From(Settings("  Pre-production  "), isFake: false);

        Assert.Equal("Pre-production", identity.ServiceLabel);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void From_CarriesIsFake(bool isFake)
    {
        var identity = NotifyIdentity.From(Settings("Label"), isFake);

        Assert.Equal(isFake, identity.IsFake);
    }
}
