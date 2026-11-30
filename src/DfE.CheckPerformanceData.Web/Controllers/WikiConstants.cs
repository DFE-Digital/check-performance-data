using DfE.CheckPerformanceData.Application.Admin;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The two role codes that the CMS code checks. See AdminRoles for all four admin roles (#931).
public static class WikiConstants
{
    public const string EditorRole = AdminRoles.ContentAdmin;
    public const string AdminRole = AdminRoles.SuperAdmin;
}
