namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Top-level link. It was the only tile left under a "Window administration" group, so the group
// is gone and this entry stands by itself, like Dashboard. #931: it uses the read-only
// ViewWindowRequests key, because Ops Admin and Support Admin open the list too.
public sealed record ManageWindowNavEntry : IAdminNavEntry
{
    public string Key => AdminNavKeys.ViewWindowRequests;
    public string? ParentKey => null;
    public string Title => "Manage windows";
    public string Description => "Browse and manage windows for the service.";
    public string Url => "/admin/windows";
    public bool Enabled => true;
    public int Order => 30;
}
