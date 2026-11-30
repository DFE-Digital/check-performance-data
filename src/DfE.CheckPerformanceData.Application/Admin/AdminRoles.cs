using System.Security.Claims;

namespace DfE.CheckPerformanceData.Application.Admin;

// The four admin roles (#931). Each value is the DfE Sign-in role code. The Role settings grid
// decides what each role can open. Super Admin always has every section.
public static class AdminRoles
{
    public const string SuperAdmin = "cypmd_admin";
    public const string ContentAdmin = "cypmd_content_access_user";
    public const string OpsAdmin = "cypmd_ops_admin";
    public const string SupportAdmin = "cypmd_support_admin";

    public static readonly IReadOnlyList<string> All = [SuperAdmin, ContentAdmin, OpsAdmin, SupportAdmin];

    /// <summary>True when the user has one or more of the four admin roles.</summary>
    public static bool IsAdmin(ClaimsPrincipal user) => All.Any(user.IsInRole);
}
