namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Live admin nav tile: the email template CMS. Order 20 under Notifications (Statistics takes 10).
public sealed record EmailTemplatesNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.NotificationTemplates;
    public string? ParentKey => AdminNavKeys.NotificationsGroup;
    public string Title => "Email templates";
    public string Description => "Write, preview and publish the emails sent to people who follow pages or join mailing lists.";
    public string Url => "/admin/notifications/templates";
    public bool Enabled => true;
    public int Order => 70;
}
