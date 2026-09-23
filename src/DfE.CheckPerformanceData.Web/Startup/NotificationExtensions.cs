using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
