using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Analytics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin;

// A refused admin request can sit on a notification link that carries a live token in its path.
// The refusal log is stored and can be exported, so it holds the masked path, never the token.
public sealed class RequireAdminSectionRefusalRedactionTests
{
    private const string RawToken = "AbCdEf0123456789AbCdEf0123456789AbCdEf012345";
    private const string TokenPath =
        "/notifications/preferences/" + RawToken + "/pages/11111111-1111-1111-1111-111111111111/stop";

    [Fact]
    public async Task RefusalLog_OnATokenPath_HoldsTheMaskedPath_NotTheToken()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), "app-logs").Returns(false);
        var logger = new RecordingLogger<RequireAdminSectionAttribute>();
        var services = new ServiceCollection()
            .AddSingleton(policy)
            .AddSingleton<ILogger<RequireAdminSectionAttribute>>(logger)
            .BuildServiceProvider();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-1")], authenticationType: "test"));
        var http = new DefaultHttpContext { User = user, RequestServices = services };
        http.Request.Path = TokenPath;
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);

        await new RequireAdminSectionAttribute("app-logs").OnAuthorizationAsync(context);

        var message = Assert.Single(logger.Entries).Message;
        Assert.DoesNotContain(RawToken, message);
        Assert.Contains(QueryRedaction.RedactPath(TokenPath)!, message);
        Assert.Contains(QueryRedaction.Mask, message);
    }
}
