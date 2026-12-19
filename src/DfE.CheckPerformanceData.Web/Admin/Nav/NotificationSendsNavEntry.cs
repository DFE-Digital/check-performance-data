namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record NotificationSendsNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationSends;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Send history";
    public string Description =>
        "Every email sent to people who follow a page: how far it got, what was delivered and what failed.";
    public string Url => "/admin/notifications/sends";
    public bool Enabled => true;
    public int Order => 50;
}
