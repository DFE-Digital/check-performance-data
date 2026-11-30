using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Impersonation;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin;

// #931: every admin role starts on the Administration page. A school user, or an admin who is
// viewing as a school, keeps the school landing page.
public sealed class AdminStartPageServiceTests
{
    private readonly IEstablishmentViewContext _view = Substitute.For<IEstablishmentViewContext>();

    private static ClaimsPrincipal User(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    [Theory]
    [InlineData(AdminRoles.SuperAdmin, AdminStartPage.Administration)]
    [InlineData(AdminRoles.OpsAdmin, AdminStartPage.Administration)]
    [InlineData(AdminRoles.SupportAdmin, AdminStartPage.Administration)]
    [InlineData(AdminRoles.ContentAdmin, AdminStartPage.Administration)]
    [InlineData("cypmd_user", AdminStartPage.None)]
    public void EachRole_StartsOnItsStartPage(string role, AdminStartPage expected)
    {
        Assert.Equal(expected, new AdminStartPageService(_view).Get(User(role)));
    }

    [Fact]
    public void AnAdminViewingAsASchool_KeepsTheSchoolLandingPage()
    {
        _view.IsImpersonating.Returns(true);

        Assert.Equal(AdminStartPage.None, new AdminStartPageService(_view).Get(User(AdminRoles.SuperAdmin)));
    }
}
