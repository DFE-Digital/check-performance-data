namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Group descriptor: top-level Notifications section. Content-adjacent work, so it sits between
// CMS administration (10) and System administration (20).
//
// Child order slots, kept together here so a reader sees the whole shape in one place:
// Statistics 10, Email templates 20, Mailing lists 30, Subscribers 35, Pages 37, Email rules 40,
// Send history 50, Email log 55, Email settings 60.
public sealed record NotificationsGroupNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationsGroup;
    public string? ParentKey => null;
    public string Title => "Notifications";
    public string Description => "Email templates, mailing lists and the emails this service has sent.";
    public string Url => string.Empty;
    public bool Enabled => true;
    public int Order => 15;
}
