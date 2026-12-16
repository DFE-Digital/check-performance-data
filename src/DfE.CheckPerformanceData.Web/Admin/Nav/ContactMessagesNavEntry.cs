namespace DfE.CheckPerformanceData.Web.Admin.Nav;

public sealed record ContactMessagesNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.ContactMessages;
    public string? ParentKey => AdminNavKeys.MessagesGroup;
    public string Title => "Contact us messages";
    public string Description => "Messages that people sent with the Contact us form, with links to their Zendesk tickets.";
    public string Url => "/admin/contact-messages";
    public bool Enabled => true;
    public int Order => 5;
}
