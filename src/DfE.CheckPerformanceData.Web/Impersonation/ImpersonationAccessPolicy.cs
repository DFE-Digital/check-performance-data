using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Authentication;

namespace DfE.CheckPerformanceData.Web.Impersonation;

// Who can use Search for a school (#931). The Role settings grid decides it with the
// "impersonation" section, like every other admin area. A dev impersonation identity is always
// refused: it has no real DfE Sign-in account to audit.
public sealed class ImpersonationAccessPolicy(IAdminAccessPolicy accessPolicy)
{
    public async Task<bool> CanAccessAsync(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && !user.Identities.Any(i => i.AuthenticationType == DevImpersonationConstants.Scheme)
        && await accessPolicy.CanAccessAsync(user, AdminNavKeys.Impersonation);
}
