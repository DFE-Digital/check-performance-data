using DfE.CheckPerformanceData.Web.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Diagnostics;

public sealed class RequestLogLevelTests
{
    private static DefaultHttpContext Request(string path, int statusCode)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.StatusCode = statusCode;
        return context;
    }

    [Theory]
    [InlineData("/healthcheck", 200)]
    [InlineData("/css/site.css", 200)]
    [InlineData("/css/site.css", 304)]
    [InlineData("/js/instant-search.js", 200)]
    [InlineData("/favicon.ico", 200)]
    [InlineData("/govuk-frontend.min.css", 200)]
    [InlineData("/govuk-frontend.min.js", 304)]
    [InlineData("/cms/custom.css", 200)]
    [InlineData("/cms/custom.js", 200)]
    [InlineData("/assets/images/favicon.svg", 200)]
    [InlineData("/images/department-for-education_white.png", 200)]
    public void QuietPath_WithASuccessfulResponse_UsesTheQuietLevel(string path, int statusCode)
    {
        var level = RequestLogLevel.For(Request(path, statusCode), null, new RequestLogOptions());

        Assert.Equal(LogEventLevel.Verbose, level);
    }

    [Fact]
    public void QuietPath_WithAClientError_IsLoggedAtInformation()
    {
        var level = RequestLogLevel.For(Request("/css/missing.css", 404), null, new RequestLogOptions());

        Assert.Equal(LogEventLevel.Information, level);
    }

    [Fact]
    public void QuietPath_WithAServerError_IsLoggedAtError()
    {
        var level = RequestLogLevel.For(Request("/healthcheck", 503), null, new RequestLogOptions());

        Assert.Equal(LogEventLevel.Error, level);
    }

    [Fact]
    public void QuietPath_WithAnException_IsLoggedAtError()
    {
        var level = RequestLogLevel.For(
            Request("/css/site.css", 200), new InvalidOperationException("boom"), new RequestLogOptions());

        Assert.Equal(LogEventLevel.Error, level);
    }

    [Theory]
    [InlineData("/", 200, LogEventLevel.Information)]
    [InlineData("/does-not-exist", 404, LogEventLevel.Information)]
    [InlineData("/cmpd", 500, LogEventLevel.Error)]
    public void NormalPath_UsesTheFrameworkRule(string path, int statusCode, LogEventLevel expected)
    {
        var level = RequestLogLevel.For(Request(path, statusCode), null, new RequestLogOptions());

        Assert.Equal(expected, level);
    }

    [Theory]
    [InlineData("/journey")]
    [InlineData("/cssx")]
    [InlineData("/healthchecker")]
    [InlineData("/cms/page")]
    public void ThePrefixMatchesWholeSegmentsOnly(string path)
    {
        var level = RequestLogLevel.For(Request(path, 200), null, new RequestLogOptions());

        Assert.Equal(LogEventLevel.Information, level);
    }

    [Theory]
    [InlineData("/HealthCheck")]
    [InlineData("/CSS/Site.css")]
    public void ThePrefixIgnoresCase(string path)
    {
        var level = RequestLogLevel.For(Request(path, 200), null, new RequestLogOptions());

        Assert.Equal(LogEventLevel.Verbose, level);
    }

    [Fact]
    public void TheQuietLevelComesFromTheOptions()
    {
        var options = new RequestLogOptions { QuietLevel = LogEventLevel.Information };

        var level = RequestLogLevel.For(Request("/healthcheck", 200), null, options);

        Assert.Equal(LogEventLevel.Information, level);
    }

    [Fact]
    public void AConfiguredPrefixMakesAnotherPathQuiet()
    {
        var options = new RequestLogOptions();
        options.QuietPathPrefixes.Add("/ping");

        var level = RequestLogLevel.For(Request("/ping", 200), null, options);

        Assert.Equal(LogEventLevel.Verbose, level);
    }
}
