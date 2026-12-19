using System.Net;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Startup;

// The rate-limit refusal log is stored and can be exported, so a request path that carries a live
// notification token is logged masked, never raw.
public sealed class ContactFormRateLimitLogTests
{
    private const string RawToken = "AbCdEf0123456789AbCdEf0123456789AbCdEf012345";
    private const string TokenPath =
        "/notifications/preferences/" + RawToken + "/pages/11111111-1111-1111-1111-111111111111/stop";

    [Fact]
    public async Task RateLimitRefusalLog_OnATokenPath_HoldsTheMaskedPath_NotTheToken()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Zendesk:UseFake"] = "true";
        builder.AddCpdContactForm();
        using var appServices = builder.Services.BuildServiceProvider();
        var options = appServices.GetRequiredService<IOptions<RateLimiterOptions>>().Value;

        var logger = new RecordingLogger<object>();
        var factory = Substitute.For<ILoggerFactory>();
        factory.CreateLogger(Arg.Any<string>()).Returns(logger);
        var requestServices = new ServiceCollection().AddSingleton(factory).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = requestServices };
        http.Request.Path = TokenPath;
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");

        await options.OnRejected!(new OnRejectedContext { HttpContext = http, Lease = null! }, CancellationToken.None);

        var message = Assert.Single(logger.Entries).Message;
        Assert.DoesNotContain(RawToken, message);
        Assert.Contains(QueryRedaction.RedactPath(TokenPath)!, message);
        Assert.Contains(QueryRedaction.Mask, message);
    }
}
