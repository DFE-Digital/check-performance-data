using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Impersonation;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Impersonation;

// An ImpersonationAccessPolicy whose grid gives "impersonation" to Super Admin only, as the
// default grid does for that role.
internal static class TestImpersonationAccess
{
    public static ImpersonationAccessPolicy SuperAdminOnly()
    {
        var grid = Substitute.For<IAdminAccessPolicy>();
        grid.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>())
            .Returns(call => call.Arg<ClaimsPrincipal>().IsInRole(AdminRoles.SuperAdmin));
        return new ImpersonationAccessPolicy(grid);
    }
}
