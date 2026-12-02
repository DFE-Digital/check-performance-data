namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record NotificationRulesNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationRules;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Email rules";
    public string Description => "Decide which pages can notify the people watching them, and with which template.";
    public string Url => "/admin/notifications/rules";
    public bool Enabled => true;
    public int Order => 80;
}
