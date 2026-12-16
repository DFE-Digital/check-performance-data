using DfE.CheckPerformanceData.Application.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Logging;

public sealed class AppLogRetentionTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(14, 14)]
    [InlineData(90, 90)]
    [InlineData(91, 90)]
    public void ClampDays_KeepsTheValueInsideTheBounds(int configured, int expected)
    {
        Assert.Equal(expected, AppLogRetention.ClampDays(configured));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(60, 60)]
    [InlineData(1440, 1440)]
    [InlineData(1441, 1440)]
    [InlineData(100_000, 1440)]
    public void ResolveIntervalMinutes_UsesTheDefaultForZeroAndNegative_AndCapsTheMaximum(int configured, int expected)
    {
        Assert.Equal(expected, AppLogRetention.ResolveIntervalMinutes(configured));
    }
}
