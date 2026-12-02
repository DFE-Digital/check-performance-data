namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Tile under the Notifications group. Sibling order: Statistics 10, Email templates 20,
// Mailing lists 30, Subscribers 35, Pages 37, Email rules 40, Send history 50, Email log 55,
// Email settings 60 — see NotificationsGroupNavEntry.
public sealed record NotifySettingsNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationSettings;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Email settings";
    public string Description =>
        "The GOV.UK Notify API key, the email template and reply-to IDs, and whether the system sends email.";
    public string Url => "/admin/notifications/settings";
    public bool Enabled => true;
    public int Order => 90;
}
