using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
}
