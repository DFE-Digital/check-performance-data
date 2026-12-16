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
}
