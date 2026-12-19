using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>The statistics service works out the reporting window from its own clock, so the
/// dashboard controller takes no clock.</summary>
public sealed class NotificationStatsServiceWindowTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 30, 0, DateTimeKind.Utc);

    private static NotificationStatsService Sut() =>
        new(Substitute.For<IPortalDbContext>(), new FakeTimeProvider(new DateTimeOffset(Now)));

    [Fact]
    public void ResolveWindow_ReturnsTheClocksNow()
    {
        Assert.Equal(Now, Sut().ResolveWindow(null, null, null).NowUtc);
    }

    [Fact]
    public void ResolveWindow_ResolvesACustomRangeAgainstTheClock()
    {
        var from = Now.Date.AddDays(-10);
        var to = Now.Date.AddDays(-3);

        var resolved = Sut().ResolveWindow("custom", from, to);

        Assert.Equal(NotificationStatsWindow.Resolve("custom", from, to, Now), resolved.Window);
        Assert.Equal("custom", resolved.Window.RangeKey);
    }

    [Fact]
    public void ResolveWindow_WithNoUsableDates_FallsBackToTheDefault()
    {
        Assert.Equal("90d", Sut().ResolveWindow("custom", null, null).Window.RangeKey);
    }
}
