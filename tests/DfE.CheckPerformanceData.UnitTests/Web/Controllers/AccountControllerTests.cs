using System.Security.Claims;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

// #931: the no access page has words for two cases. A failed sign-in has no auth cookie. A
// signed-in user was refused one admin page.
public sealed class AccountControllerTests
{
    private static AccountController Controller(ClaimsPrincipal user) => new()
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
    };

    [Fact]
    public void NoAccess_AfterAFailedSignIn_ShowsTheSignInPage()
    {
        var result = Assert.IsType<ViewResult>(Controller(new ClaimsPrincipal(new ClaimsIdentity())).NoAccess());

        Assert.Null(result.ViewName);
    }

    [Fact]
    public void NoAccess_ForASignedInUser_ShowsTheRefusedPageWords()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "id")], "test"));

        var result = Assert.IsType<ViewResult>(Controller(user).NoAccess());

        Assert.Equal("NoPageAccess", result.ViewName);
    }
}
