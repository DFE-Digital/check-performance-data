using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Configuration;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyServiceRegistrationTests
{
    private static IConfiguration Config(bool? useFake)
    {
        var values = new Dictionary<string, string?> { ["environment"] = "Development" };
        if (useFake.HasValue)
            values["Notify:UseFake"] = useFake.Value ? "true" : "false";

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void ShouldUseFake_ReturnsTrue_WhenConfigAbsent()
    {
        var config = Config(null);

        var result = NotifyServiceRegistration.ShouldUseFake(config);

        Assert.True(result);
    }

    [Fact]
    public void ShouldUseFake_ReturnsFalse_WhenConfigIsFalse()
    {
        var config = Config(false);

        var result = NotifyServiceRegistration.ShouldUseFake(config);

        Assert.False(result);
    }

    [Fact]
    public void ShouldUseFake_ReturnsTrue_WhenConfigIsTrue()
    {
        var config = Config(true);

        var result = NotifyServiceRegistration.ShouldUseFake(config);

        Assert.True(result);
    }
}
