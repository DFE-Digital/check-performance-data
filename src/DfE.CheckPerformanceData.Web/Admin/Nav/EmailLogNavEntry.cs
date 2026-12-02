namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record EmailLogNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.EmailLog;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Email log";
    public string Description =>
        "Every email the service has tried to send, whether it went or not, with the option to resend or delete it.";
    public string Url => "/admin/notifications/email-log";
    public bool Enabled => true;
    public int Order => 60;
}
