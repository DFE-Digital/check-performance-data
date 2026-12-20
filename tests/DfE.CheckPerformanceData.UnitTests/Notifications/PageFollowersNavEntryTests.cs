using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class PageFollowersNavEntryTests
{
    [Fact]
    public void HasTheExpectedShape()
    {
        var entry = new PageFollowersNavEntry();

        Assert.Equal(AdminNavKeys.PageFollowers, entry.Key);
        Assert.Equal("page-followers", entry.Key);
        Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
        Assert.Equal("Pages", entry.Title);
        Assert.Equal("/admin/notifications/pages", entry.Url);
        Assert.True(entry.Enabled);
        Assert.Equal(40, entry.Order);
    }

    [Fact]
    public void IsRegisteredByAddAdminNavEntries()
    {
        var services = new ServiceCollection();
        services.AddAdminNavEntries();

        using var provider = services.BuildServiceProvider();

        Assert.Contains(provider.GetServices<IAdminNavEntry>(), e => e.Key == AdminNavKeys.PageFollowers);
    }
}
