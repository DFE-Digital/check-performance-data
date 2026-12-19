using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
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
        // the service below lives here rather than in AddPersistenceDependencies alongside the rest
        // of the notifications module.
        services.AddSingleton(sp =>
        {
            var environment = sp.GetRequiredService<IHostEnvironment>();
            return new NotificationHostEnvironment(environment.EnvironmentName, environment.IsDevelopment());
        });

        // The recipient-hash key store and the hasher built on it are registered here and again in
        // the worker (see WorkerServiceExtensions), because both hosts share the one
        // Data Protection key ring the store's key is encrypted with.
        services.AddNotificationRecipientHashing();
        services.AddNotifyServiceSettingsStore();

        // Shared by TemplateTestSendService (built internally from the same three dependencies,
        // to keep its own constructor and its integration tests unchanged) and by TestEmailService
        // — the admin test-email form reuses the same limiter keys so the two forms share one
        // allowance rather than each having its own.
        services.AddScoped(sp => new TestSendRateLimits(
            sp.GetRequiredService<IRateLimiter>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<NotificationAbuseSettings>>().Value,
            sp.GetRequiredService<NotificationHostEnvironment>()));

        services.AddScoped<ITemplateTestSendService, DfE.CheckPerformanceData.Persistence.Notifications.TemplateTestSendService>();

        // The admin test-email form: a plain email to an address the caller chose, gated by the
        // same TestSendRateLimits above so it shares one allowance with template test sends.
        services.AddScoped<ITestEmailService, DfE.CheckPerformanceData.Persistence.Notifications.TestEmailService>();
        services.AddScoped<TestSendBatchRunner>();

        // The admin email log's resend. Web only, because its guard spends the same
        // TestSendRateLimits allowance as the two test-send forms above.
        services.AddScoped<IEmailResendGuard, DfE.CheckPerformanceData.Persistence.Notifications.EmailResendGuard>();
        services.AddScoped<IEmailLinkRenewer, DfE.CheckPerformanceData.Persistence.Notifications.EmailLinkRenewer>();
        services.AddScoped<IEmailLogResender, DfE.CheckPerformanceData.Infrastructure.Notify.EmailLogResender>();

        // Checks the API key and template id from the settings page without sending anything.
        services.AddScoped<INotifyKeyVerifier, DfE.CheckPerformanceData.Persistence.Notifications.NotifyKeyVerifier>();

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

        // The open sign-up form queues its confirmation email and returns; a background service
        // sends it. The form then takes the same time for a known address, which gets no email, as
        // for a new one. Web only, because only the Web host serves the form.
        services.AddScoped<SignupConfirmationSender>();
        services.AddSingleton<Notify.SignupConfirmationQueue>();
        services.AddSingleton<ISignupConfirmationQueue>(sp =>
            sp.GetRequiredService<Notify.SignupConfirmationQueue>());
        services.AddHostedService<Notify.SignupConfirmationBackgroundService>();

        // The page follow queues its welcome email and redirects; a background service sends it.
        services.AddSingleton<Notify.PageFollowWelcomeQueue>();
        services.AddSingleton<IPageFollowWelcomeQueue>(sp =>
            sp.GetRequiredService<Notify.PageFollowWelcomeQueue>());
        services.AddHostedService<Notify.PageFollowWelcomeBackgroundService>();

        return services;
    }
}
