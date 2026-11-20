namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record PageFollowersNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.PageFollowers;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Pages";
    public string Description =>
        "See which pages people follow, how many followers each has, and remove someone from a page.";
    public string Url => "/admin/notifications/pages";
    public bool Enabled => true;
    public int Order => 37;
}
