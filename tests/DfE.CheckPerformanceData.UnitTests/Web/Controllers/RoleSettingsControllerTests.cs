using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

// #931: the grid has a column for each of the four admin roles, also before a role has a grant.
public sealed class RoleSettingsControllerTests
{
    [Fact]
    public async Task Index_ShowsAColumnForEachAdminRole_WhenNoGrantsExist()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.GetAllGrantsAsync().Returns(new List<RoleSectionAccessGrant>());
        var http = new DefaultHttpContext();
        var controller = new RoleSettingsController(policy)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var result = Assert.IsType<ViewResult>(await controller.Index());

        var roles = Assert.IsType<RoleSettingsViewModel>(result.Model).Roles;
        Assert.All(AdminRoles.All, role => Assert.Contains(role, roles));
    }
}
