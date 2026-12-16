using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

public sealed class NotificationStatsWindowTests
{
    [Fact]
    public void NoRange_DefaultsToTheLast90Days()
    {
        var now = DateTime.UtcNow;

        var window = NotificationStatsWindow.Resolve(null, null, null, now);

        Assert.Equal(now.AddDays(-90), window.FromUtc);
        Assert.Equal(now, window.ToUtc);
        Assert.Equal("90d", window.RangeKey);
        Assert.Equal(VolumeBucketSize.Week, window.BucketSize);
    }

    [Fact]
    public void Preset30d_IsDailyBuckets()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve("30d", null, null, now);

        Assert.Equal(now.AddDays(-30), window.FromUtc);
        Assert.Equal(now, window.ToUtc);
        Assert.Equal("30d", window.RangeKey);
        Assert.Equal(VolumeBucketSize.Day, window.BucketSize);
    }

    [Fact]
    public void Preset90d_IsWeeklyBuckets()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve("90d", null, null, now);

        Assert.Equal(now.AddDays(-90), window.FromUtc);
        Assert.Equal(VolumeBucketSize.Week, window.BucketSize);
    }

    [Fact]
    public void Preset12m_Is365DaysMonthlyBuckets()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve("12m", null, null, now);

        Assert.Equal(now.AddDays(-365), window.FromUtc);
        Assert.Equal(now, window.ToUtc);
        Assert.Equal("12m", window.RangeKey);
        Assert.Equal(VolumeBucketSize.Month, window.BucketSize);
    }

    [Fact]
    public void UnknownRange_FallsBackToTheDefault()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve("nonsense", null, null, now);

        Assert.Equal("90d", window.RangeKey);
        Assert.Equal(now.AddDays(-90), window.FromUtc);
    }

    [Fact]
    public void Custom_ToIsAnInclusiveEndDate()
    {
        var now = DateTime.UtcNow;
        var from = now.Date.AddDays(-10);
        var to = now.Date.AddDays(-3);

        var window = NotificationStatsWindow.Resolve("custom", from, to, now);

        Assert.Equal(from, window.FromUtc);
        Assert.Equal(now.Date.AddDays(-2), window.ToUtc);
        Assert.Equal("custom", window.RangeKey);
        Assert.Equal(VolumeBucketSize.Day, window.BucketSize);
    }

    [Fact]
    public void Custom_SameDay_IsOneWholeDay()
    {
        var now = DateTime.UtcNow;
        var day = now.Date.AddDays(-5);

        var window = NotificationStatsWindow.Resolve("custom", day, day, now);

        Assert.Equal(TimeSpan.FromDays(1), window.ToUtc - window.FromUtc);
    }

    [Fact]
    public void Custom_EndInTheFuture_IsClampedToNow()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve(
            "custom", now.Date.AddDays(-10), now.Date.AddDays(10), now);

        Assert.Equal(now, window.ToUtc);
    }

    [Fact]
    public void Custom_StartBeyond365Days_IsClampedTo365DaysBeforeNow()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve(
            "custom", now.AddDays(-400), now.Date, now);

        Assert.Equal(now.AddDays(-365), window.FromUtc);
    }

    [Fact]
    public void Custom_FromAfterTo_FallsBackToTheDefault()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve(
            "custom", now.Date.AddDays(-3), now.Date.AddDays(-10), now);

        Assert.Equal("90d", window.RangeKey);
        Assert.Equal(now.AddDays(-90), window.FromUtc);
    }

    [Fact]
    public void Custom_MissingEitherDate_FallsBackToTheDefault()
    {
        var now = DateTime.UtcNow;

        var missingFrom = NotificationStatsWindow.Resolve("custom", null, now.Date, now);
        var missingTo = NotificationStatsWindow.Resolve("custom", now.Date.AddDays(-5), null, now);

        Assert.Equal("90d", missingFrom.RangeKey);
        Assert.Equal("90d", missingTo.RangeKey);
    }

    [Fact]
    public void Custom_Over120Days_IsMonthlyBuckets()
    {
        var now = DateTime.UtcNow;
        var window = NotificationStatsWindow.Resolve(
            "custom", now.Date.AddDays(-200), now.Date, now);

        Assert.Equal(VolumeBucketSize.Month, window.BucketSize);
    }

    [Fact]
    public void TheResolverNeverReadsTheWallClock()
    {
        var pastNow = DateTime.UtcNow.AddYears(-3);
        var from = pastNow.Date.AddDays(-10);
        var to = pastNow.Date.AddDays(-3);

        var window = NotificationStatsWindow.Resolve("custom", from, to, pastNow);

        Assert.Equal(from, window.FromUtc);
        Assert.Equal(pastNow.Date.AddDays(-2), window.ToUtc);
    }

    [Fact]
    public void ACustomEndOfTheLastPossibleDate_IsClampedToNow_InsteadOfOverflowing()
    {
        var now = DateTime.UtcNow;

        var window = NotificationStatsWindow.Resolve(
            "custom", now.Date.AddDays(-10), DateTime.MaxValue, now);

        Assert.Equal(now.Date.AddDays(-10), window.FromUtc);
        Assert.Equal(now, window.ToUtc);
    }

    [Fact]
    public void ACustomStartOfTheFirstPossibleDate_IsClampedToTheEarliestAllowed()
    {
        var now = DateTime.UtcNow;

        var window = NotificationStatsWindow.Resolve(
            "custom", DateTime.MinValue, now.Date, now);

        Assert.Equal(now.AddDays(-365), window.FromUtc);
    }
}
