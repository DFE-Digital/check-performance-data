namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record NotificationStatsNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationStats;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Statistics";
    public string Description => "Subscriber numbers, delivery outcomes and health checks for email notifications.";
    public string Url => "/admin/notifications/stats";
    public bool Enabled => true;
    public int Order => 10;
}
