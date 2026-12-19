using DfE.CheckPerformanceData.Web.Analytics;
using System.Threading.RateLimiting;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.ContactForm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class ContactFormExtensions
{
    /// <summary>
    /// Registers the Contact us form: the form definition from the image, the ticket sending, and
    /// the rate limit policy on the form's POST action.
    /// </summary>
    public static WebApplicationBuilder AddCpdContactForm(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        var contentRoot = builder.Environment.ContentRootPath;
        services.AddSingleton<IContactFormDefinitionSource>(new FileSystemContactFormDefinitionSource(contentRoot));
        services.AddContactTicketSending(configuration);
        services.AddScoped<IContactMessageAdminService, ContactMessageAdminService>();

        var settings = configuration.GetSection(ContactFormSettings.SectionName).Get<ContactFormSettings>()
            ?? new ContactFormSettings();

        services.AddRateLimiter(options =>
        {
            // The in-memory limit is for each replica. With more than one replica, a client can
            // send up to the limit to each one.
            options.AddPolicy(ContactFormSettings.RateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ClientIp(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = settings.RateLimitPermits,
                        Window = TimeSpan.FromMinutes(settings.RateLimitWindowMinutes),
                        QueueLimit = 0,
                    }));

            // 429 with no body. The status code page middleware re-executes it to
            // HomeController.NotFound, which shows the "too many messages" page.
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(ContactFormExtensions));
                logger.LogWarning(
                    "Security: rate limit refused a request. Policy={Policy} ClientIp={ClientIp} Path={Path}",
                    ContactFormSettings.RateLimitPolicy,
                    ClientIp(context.HttpContext),
                    QueryRedaction.RedactPath(context.HttpContext.Request.Path.Value));
                return ValueTask.CompletedTask;
            };
        });

        return builder;
    }

    // UseForwardedHeaders runs first in the pipeline, so this is the client address from the
    // ingress's X-Forwarded-For, not the address of the ingress.
    private static string ClientIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
