using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class NotificationExtensions
{
    public static IServiceCollection AddCpdNotifications(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Limits on the two endpoints that let a request cause mail to an address the caller chose.
        // Bound without validation so a missing section means the defaults rather than a service
        // that will not start — a rate limit is a safety net, and an absent one must fail closed to
        // the default rather than open or fatal.
        services.Configure<NotificationAbuseSettings>(
            configuration.GetSection(NotificationAbuseSettings.SectionName));

        services.AddScoped<IEmailLinkGenerator, Notify.EmailLinkGenerator>();

        // Web-only: neither Application nor Persistence references Hosting.Abstractions, so the
        // hosting environment is captured here once and handed down as a plain record. Sending a
        // test email is itself a Web-only feature (there is no worker surface for it), which is why
        // this registration — and the hasher and service below — live here rather than in
        // AddPersistenceDependencies alongside the rest of the notifications module.
        services.AddSingleton(sp =>
        {
            var environment = sp.GetRequiredService<IHostEnvironment>();

            // Deployed DEV runs ASPNETCORE_ENVIRONMENT=Development but does not set
            // Dev:ToolsEnabled, so the committed fallback hash key (see HmacRecipientHasher) must
            // only be live for a local development host, not everywhere IsDevelopment is true.
            var allowsDevelopmentHashKey =
                environment.IsDevelopment() && configuration.GetValue<bool>(SettingKeys.DevToolsEnabled);

            return new NotificationHostEnvironment(
                environment.EnvironmentName, environment.IsDevelopment(), allowsDevelopmentHashKey);
        });
        services.AddScoped<IRecipientHasher, DfE.CheckPerformanceData.Persistence.Notifications.HmacRecipientHasher>();
        services.AddScoped<ITemplateTestSendService, DfE.CheckPerformanceData.Persistence.Notifications.TemplateTestSendService>();

        // The email-template admin area's preview pane. Web only — the worker never previews
        // anything, it only sends. AddMemoryCache is already registered by Persistence.
        services.AddScoped<IEmailTemplatePreviewService, DfE.CheckPerformanceData.Infrastructure.Notify.NotifyTemplatePreviewService>();

        // The notifications module's own mail (confirmations, page-change notices) is registered by
        // AddNotifyService, alongside the INotifyEmailClient it depends on — so no host can resolve
        // one without the other. Separate from INotifyService, which carries the six transactional
        // journey emails and has a personalisation contract shaped around change requests.

        services.AddScoped<IRequestNotificationService, DfE.CheckPerformanceData.Infrastructure.Notify.RequestNotificationService>();

        // Email sending is fire-and-forget: the request thread enqueues onto an in-process channel
        // (ChannelNotificationDispatcher, a singleton shared with the background worker) and returns;
        // NotificationBackgroundService drains the channel and resolves recipients + sends off-thread
        // via NotificationSender. The INotificationDispatcher seam lets this become a durable queue later.
        services.AddScoped<INotificationSender, DfE.CheckPerformanceData.Infrastructure.Notify.NotificationSender>();
        services.AddSingleton<Notify.ChannelNotificationDispatcher>();
        services.AddSingleton<INotificationDispatcher>(sp =>
            sp.GetRequiredService<Notify.ChannelNotificationDispatcher>());
        services.AddHostedService<Notify.NotificationBackgroundService>();

        return services;
    }
}
