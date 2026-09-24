using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

public sealed class SendVolumeGuardTests
{
    [Fact]
    public void AtTheCeiling_IsAllowed()
    {
        var verdict = SendVolumeGuard.Evaluate(5000, 5000, []);
        Assert.False(verdict.ExceedsCeiling);
    }

    [Fact]
    public void OneAboveTheCeiling_Exceeds()
    {
        var verdict = SendVolumeGuard.Evaluate(5001, 5000, []);
        Assert.True(verdict.ExceedsCeiling);
    }

    [Fact]
    public void TenTimesTheMedian_IsNotAnomalous_ButOneMoreIs()
    {
        var trailing = Enumerable.Repeat(100, 5).ToList();

        var atTen = SendVolumeGuard.Evaluate(1000, 100_000, trailing);
        var overTen = SendVolumeGuard.Evaluate(1001, 100_000, trailing);

        Assert.False(atTen.IsAnomalous);
        Assert.True(overTen.IsAnomalous);
    }

    [Fact]
    public void FewerThanFiveEarlierSends_IsNeverAnomalous()
    {
        var trailing = Enumerable.Repeat(10, 4).ToList();

        var verdict = SendVolumeGuard.Evaluate(100_000, 1_000_000, trailing);

        Assert.False(verdict.IsAnomalous);
        Assert.Null(verdict.TrailingMedian);
    }

    [Fact]
    public void AZeroMedian_IsNeverAnomalous()
    {
        var trailing = Enumerable.Repeat(0, 6).ToList();

        var verdict = SendVolumeGuard.Evaluate(500, 1_000_000, trailing);

        Assert.False(verdict.IsAnomalous);
    }

    [Fact]
    public void MedianOfAnEvenCount_IsTheMeanOfTheMiddleTwo()
    {
        var trailing = new List<int> { 10, 20, 30, 40, 50, 60 };

        var verdict = SendVolumeGuard.Evaluate(1, 1_000_000, trailing);

        Assert.Equal(35d, verdict.TrailingMedian);
    }
}
