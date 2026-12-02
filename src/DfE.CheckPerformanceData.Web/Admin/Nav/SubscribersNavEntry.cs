namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record SubscribersNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.Subscribers;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Subscribers";
    public string Description =>
        "Find a person by email address, name or organisation, see what we hold about them, stop emails or erase their data.";
    public string Url => "/admin/notifications/subscribers";
    public bool Enabled => true;
    public int Order => 35;
}
