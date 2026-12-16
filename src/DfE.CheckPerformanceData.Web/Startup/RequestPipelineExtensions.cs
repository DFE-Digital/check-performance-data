using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Diagnostics;
using DfE.CheckPerformanceData.Web.Middleware;
using GovUk.Frontend.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class RequestPipelineExtensions
{
    // Sits immediately after UseSession() so it can call Session.LoadAsync(); its
    // SetString on first access is what commits the session cookie (framework
    // lazy-writes on first store mutation). Downstream consumers therefore see a
    // stable Session.Id across requests. Also enforces the server-side absolute
    // lifetime cap that Cookie.MaxAge (a browser-side hint only) cannot.
    //
    // The site CSS/JS endpoints and media library files are left out of it: a session on those
    // requests makes the framework send no-store and a cookie, which would defeat the long cache
    // on their versioned URLs. Nothing else on those requests needs a session.
    public static IApplicationBuilder UseCpdSession(this IApplicationBuilder app) =>
        app.UseWhen(
            context => !IsSiteAsset(context.Request.Path),
            branch =>
            {
                branch.UseSession();
                branch.UseMiddleware<SessionAbsoluteLifetimeMiddleware>();
            });

    private static bool IsSiteAsset(PathString path) =>
        path.Equals("/cms/custom.css", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/cms/custom.js", StringComparison.OrdinalIgnoreCase)
        || MediaFilePaths.IsMediaFile(path);

    // The options for the one-line-per-request log. Public so a test can run them in a test host
    // and check the event that the middleware writes.
    public static void ConfigureRequestLogging(Serilog.AspNetCore.RequestLoggingOptions options)
    {
        // The middleware adds RequestMethod, RequestPath, StatusCode and Elapsed after the
        // diagnostic context, so these values are the ones in the log. Token paths (confirm,
        // preferences, unsubscribe) are masked here: the token is a credential.
        options.GetMessageTemplateProperties = (httpContext, requestPath, elapsedMs, statusCode) =>
        [
            new LogEventProperty("RequestMethod", new ScalarValue(httpContext.Request.Method)),
            new LogEventProperty("RequestPath", new ScalarValue(QueryRedaction.RedactPath(requestPath))),
            new LogEventProperty("StatusCode", new ScalarValue(statusCode)),
            new LogEventProperty("Elapsed", new ScalarValue(elapsedMs)),
        ];

        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());
            diagnosticContext.Set("IsImpersonating",
                RequestLogEnrichment.IsImpersonating(httpContext));
            // Runs once the response is complete, so HttpContext.User is whatever
            // authentication decided. IsAuthenticated false on a 302 marks a sign-in challenge.
            diagnosticContext.Set("IsAuthenticated", httpContext.User.Identity?.IsAuthenticated == true);
            if (RequestLogEnrichment.UserId(httpContext) is { } userId)
                diagnosticContext.Set("UserId", userId);
            if (RequestLogEnrichment.RedirectTarget(httpContext.Response) is { } redirect)
                diagnosticContext.Set("RedirectTarget", redirect);
        };
    }

    // ORDER IS LOAD-BEARING throughout this method — every placement comment moved from
    // Program.cs documents a real constraint. Do not reorder without reading them.
    public static WebApplication UseCpdRequestPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();

        // The level comes from RequestLogOptions, so health checks and static files log quietly.
        var requestLog = app.Services.GetRequiredService<IOptions<RequestLogOptions>>().Value;
        app.UseSerilogRequestLogging(options =>
        {
            ConfigureRequestLogging(options);
            options.GetLevel = (httpContext, _, exception) => RequestLogLevel.For(httpContext, exception, requestLog);
        });

        app.UseGovUkFrontend();

        app.MapHealthChecks(HealthCheckEndpoint.Path).AllowAnonymous();

        // Configure the HTTP request pipeline.
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Home/Error");
            // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
            app.UseHsts();
        }

        app.UseHttpsRedirection();

        app.UseMiddleware<SecurityHeadersMiddleware>();

        app.UseCpdSession();

        app.UseRouting();

        // Re-executes unmapped-route 404 responses through the MVC pipeline so users see a
        // text/html page (with the shared layout, and therefore the injected session
        // comment) instead of the framework default text/plain "Status Code: 404" body.
        // Sits after UseRouting per the framework's placement contract for status-code
        // page middleware.
        app.UseStatusCodePagesWithReExecute("/Home/NotFound");

        // After UseRouting, so it can read the [EnableRateLimiting] policy of the endpoint. After
        // the status code pages, so its 429 re-executes to the "too many messages" page.
        app.UseRateLimiter();

        app.UseAuthentication();
        app.UseMiddleware<DfE.CheckPerformanceData.Infrastructure.Authentication.SubscriberClaimNoticeMiddleware>();
        app.UseAuthorization();
        app.UseMiddleware<ImpersonationContextMiddleware>();

        app.UseCpdBigQueryAnalytics();

        // Sits after auth so the diagnostic comment sees the final principal claims;
        // before controllers so it can wrap their response body. The middleware itself
        // is a no-op when env.IsProduction() or when Diagnostics:ShowSessionFooter
        // is false / unset.
        app.UseMiddleware<DiagnosticFooterMiddleware>();

        // Emits `<!-- session: {id} -->` before </body> on every text/html response so
        // users can quote the session id back to support. Placed after auth so any
        // future admin-only variants would still see the right principal; placed after
        // SessionAbsoluteLifetimeMiddleware so Session.Id is stable (cookie committed).
        app.UseMiddleware<SessionSourceCommentMiddleware>();

        app.MapStaticAssets().AllowAnonymous();

        app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}")
            .WithStaticAssets();

        return app;
    }
}
