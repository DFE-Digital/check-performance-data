namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record MailingListsNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.MailingLists;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Mailing lists";
    public string Description => "Create mailing lists, see who has joined, and export them.";
    public string Url => "/admin/notifications/lists";
    public bool Enabled => true;
    public int Order => 20;
}
