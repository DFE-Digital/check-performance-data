using System.Reflection;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class AccountControllerSignInAgainTests
{
    [Fact]
    public void SignInAgain_ReturnsTheDefaultView()
    {
        var result = new AccountController().SignInAgain();

        var view = Assert.IsType<ViewResult>(result);
        Assert.Null(view.ViewName);
    }

    [Fact]
    public void SignInAgain_AllowsAnonymousAccess()
    {
        var method = typeof(AccountController).GetMethod(nameof(AccountController.SignInAgain))!;

        Assert.NotNull(method.GetCustomAttribute<AllowAnonymousAttribute>());
    }
}
