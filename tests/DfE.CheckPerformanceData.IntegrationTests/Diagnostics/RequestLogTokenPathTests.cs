using DfE.CheckPerformanceData.Web.Diagnostics;
using DfE.CheckPerformanceData.Web.Logging;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DfE.CheckPerformanceData.IntegrationTests.Diagnostics;

// The request log is the event that Serilog's request logging middleware writes. The test
// checks that event, because the middleware adds its own RequestPath after the diagnostic
// context, and a masked value in the diagnostic context alone does not reach the log.
public sealed class RequestLogTokenPathTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) { lock (Events) Events.Add(logEvent); }
    }

    [Theory]
    [InlineData("/notifications/preferences/SECRET-TOKEN-VALUE")]
    [InlineData("/notifications/confirm/SECRET-TOKEN-VALUE")]
    [InlineData("/notifications/unsubscribe/SECRET-TOKEN-VALUE")]
    public async Task RequestLog_NeverHoldsTheTokenFromATokenPath(string path)
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services => services.AddSerilog(logger));
                web.Configure(app =>
                {
                    app.UseSerilogRequestLogging(options =>
                    {
                        RequestPipelineExtensions.ConfigureRequestLogging(options);
                        options.Logger = logger;
                    });
                    app.Run(ctx => ctx.Response.WriteAsync("ok"));
                });
            })
            .StartAsync();

        var response = await host.GetTestClient().GetAsync(path);
        response.EnsureSuccessStatusCode();

        var requestEvent = Assert.Single(sink.Events, e => e.Properties.ContainsKey("Elapsed"));
        var rendered = requestEvent.RenderMessage() + " "
            + string.Join(" ", requestEvent.Properties.Select(p => p.Value.ToString()));
        Assert.DoesNotContain("SECRET-TOKEN-VALUE", rendered);
        Assert.Contains("[redacted]", requestEvent.Properties["RequestPath"].ToString());
    }

    [Fact]
    public async Task RequestLog_KeepsAnOrdinaryPath()
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services => services.AddSerilog(logger));
                web.Configure(app =>
                {
                    app.UseSerilogRequestLogging(options =>
                    {
                        RequestPipelineExtensions.ConfigureRequestLogging(options);
                        options.Logger = logger;
                    });
                    app.Run(ctx => ctx.Response.WriteAsync("ok"));
                });
            })
            .StartAsync();

        await host.GetTestClient().GetAsync("/admin/notifications");

        var requestEvent = Assert.Single(sink.Events, e => e.Properties.ContainsKey("Elapsed"));
        Assert.Equal("\"/admin/notifications\"", requestEvent.Properties["RequestPath"].ToString());
        Assert.Equal("\"GET\"", requestEvent.Properties["RequestMethod"].ToString());
        Assert.Equal("200", requestEvent.Properties["StatusCode"].ToString());
    }

    // Every log line written inside a request carries the hosting scope's RequestPath. The test
    // runs the service's own Serilog set-up and logs from inside a token request.
    [Fact]
    public async Task LogLinesInsideATokenRequest_NeverHoldTheToken()
    {
        var sink = new CollectingSink();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ILogEventSink>(sink);
        builder.UseCpdSerilog();
        await using var app = builder.Build();
        app.UseSerilogRequestLogging(RequestPipelineExtensions.ConfigureRequestLogging);
        app.MapGet("/notifications/preferences/{token}", (ILogger<RequestLogTokenPathTests> log) =>
        {
            log.LogWarning("Inside the request");
            return "ok";
        });
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/notifications/preferences/SECRET-TOKEN-VALUE");
        response.EnsureSuccessStatusCode();

        var inside = Assert.Single(sink.Events, e => e.MessageTemplate.Text == "Inside the request");
        Assert.True(inside.Properties.ContainsKey("RequestPath"));
        foreach (var e in sink.Events)
        {
            var text = e.RenderMessage() + " " + string.Join(" ", e.Properties.Select(p => p.Value.ToString()));
            Assert.DoesNotContain("SECRET-TOKEN-VALUE", text);
        }
    }

    [Fact]
    public void AppLogRequestPath_MasksTheToken()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/notifications/unsubscribe/SECRET-TOKEN-VALUE";
        var context = new HttpLogRequestContext(new HttpContextAccessor { HttpContext = ctx });

        Assert.DoesNotContain("SECRET-TOKEN-VALUE", context.RequestPath);
        Assert.Contains("[redacted]", context.RequestPath);
    }

    [Theory]
    [InlineData("/notifications/preferences/SECRET-TOKEN-VALUE?x=1", "/notifications/preferences/[redacted]")]
    [InlineData("https://service.example/notifications/confirm/SECRET-TOKEN-VALUE", "https://service.example/notifications/confirm/[redacted]")]
    [InlineData("/admin/notifications?q=a", "/admin/notifications")]
    public void RedirectTarget_MasksATokenPath(string location, string expected)
    {
        var ctx = new DefaultHttpContext();
        ctx.Response.StatusCode = 302;
        ctx.Response.Headers.Location = location;

        Assert.Equal(expected, RequestLogEnrichment.RedirectTarget(ctx.Response));
    }
}
