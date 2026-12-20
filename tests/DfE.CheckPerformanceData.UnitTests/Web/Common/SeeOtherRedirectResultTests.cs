using DfE.CheckPerformanceData.Web.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Routing;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Common;

public sealed class SeeOtherRedirectResultTests
{
    [Fact]
    public void Execute_sets_303_and_the_local_location()
    {
        var context = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());

        new SeeOtherRedirectResult("/notifications/preferences/abc").ExecuteResult(context);

        Assert.Equal(StatusCodes.Status303SeeOther, context.HttpContext.Response.StatusCode);
        Assert.Equal("/notifications/preferences/abc", context.HttpContext.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void Constructor_refuses_a_url_that_is_not_local(string url)
        => Assert.Throws<ArgumentException>(() => new SeeOtherRedirectResult(url));
}
