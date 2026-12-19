using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationStatsNavEntryTests
{
    [Fact]
    public void HasTheExpectedShape()
    {
        var entry = new NotificationStatsNavEntry();

        Assert.Equal(AdminNavKeys.NotificationStats, entry.Key);
        Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
        Assert.Equal("/admin/notifications/stats", entry.Url);
        Assert.True(entry.Enabled);
        Assert.Equal(10, entry.Order);
    }

    [Fact]
    public void IsRegisteredByAddAdminNavEntries()
    {
        var services = new ServiceCollection();
        services.AddAdminNavEntries();

        using var provider = services.BuildServiceProvider();
        var entries = provider.GetServices<IAdminNavEntry>().ToList();

        Assert.Contains(entries, e => e.Key == AdminNavKeys.NotificationStats);
    }
}
