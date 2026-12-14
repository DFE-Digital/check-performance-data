using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// The status code page re-executes every 4xx through HomeController.NotFound. The request log
// records the final status, so the action must keep the original code: a 400 stays a 400.
public sealed class HomeControllerNotFoundTests
{
    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status404NotFound)]
    [InlineData(StatusCodes.Status405MethodNotAllowed)]
    public void ReExecutedStatusCode_KeepsTheOriginalCode(int original)
    {
        var http = new DefaultHttpContext();
        var reExecute = Substitute.For<IStatusCodeReExecuteFeature>();
        reExecute.OriginalStatusCode.Returns(original);
        http.Features.Set(reExecute);
        var controller = new HomeController { ControllerContext = new ControllerContext { HttpContext = http } };

        controller.NotFound();

        Assert.Equal(original, http.Response.StatusCode);
    }

    [Fact]
    public void DirectRequest_Returns404()
    {
        var http = new DefaultHttpContext();
        var controller = new HomeController { ControllerContext = new ControllerContext { HttpContext = http } };

        controller.NotFound();

        Assert.Equal(StatusCodes.Status404NotFound, http.Response.StatusCode);
    }
}
