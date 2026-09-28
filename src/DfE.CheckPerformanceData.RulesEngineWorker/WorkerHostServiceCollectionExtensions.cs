using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Infrastructure.Queue;
using DfE.CheckPerformanceData.Infrastructure.Security;
using DfE.CheckPerformanceData.Persistence.Analytics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Persistence.Observability;
using DfE.CheckPerformanceData.Persistence.Repositories;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using DfE.CheckPerformanceData.RulesEngineWorker.Zendesk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.RulesEngineWorker;

// The worker's whole registration chain, in one place, so Program.cs and
// WorkerHostCompositionTests call the identical sequence rather than one hand-copying the
// other — a registration (including a hosted service) added, removed or reordered here
// shows up in both immediately, instead of a test that quietly stops representing the real
// host.
public static class WorkerHostServiceCollectionExtensions
{
    public static IServiceCollection AddCpdWorkerHostServices(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<QueueOptions>(configuration.GetSection("QueueOptions"));
        services.AddScoped<IQueueService, PostgresQueueService>();
        services.AddScoped<IQueueAdminService, QueueAdminService>();

        services.AddScoped<ISettingRepository, SettingRepository>();
        services.AddScoped<ISettingService, SettingService>();

        services.AddScoped<IMetricsSink, DbMetricsSink>();
        // Search analytics retention: the events sink + the messages service are the two purge
        // dependencies of SearchAnalyticsRetentionJob below. Registered sibling to IMetricsSink
        // rather than through AddPersistenceDependencies — the worker deliberately opts out of
        // the shared registration bundle so its manual DbContext registration (lines below) is
        // the single source of truth.
        services.AddScoped<ISearchAnalyticsSink, DbSearchAnalyticsSink>();
        services.AddScoped<ISearchMessageService, DbSearchMessageService>();

        services.AddSingleton<ICurrentUserService, WorkerCurrentUserService>();
        services.AddDbContext<PortalDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Postgres"),
                sql => sql.EnableRetryOnFailure()));
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());

        // Shares the web host's Data Protection key ring. WebApplication.CreateBuilder gives
        // this process a Data Protection registration either way, but without this call it
        // gets the framework's own default application name and a local key store, which
        // cannot decrypt anything the web host protected under the shared name below.
        services.AddCpdDataProtection(configuration);

        // Whether the real Zendesk client is the one that will actually serve requests decides how
        // strict its configuration has to be. With the fake selected — the default, so that a fresh
        // dev or test environment never pushes to real Zendesk — blank settings are expected rather
        // than an error, and demanding them would stop the worker starting in exactly the
        // environment the fake exists to serve. The consumers and the retention jobs share this
        // process, so that is all of them, over an integration none of them is using.
        services.AddZendeskApiClient(
            configuration,
            requireRealClient: !ZendeskServiceRegistration.ShouldUseFake(configuration));
        services.AddInfrastructureDependencies(configuration);
        services.AddNotifyService(configuration);

        // The delivery-status reader is worker-only (the web host never polls Notify), so it is
        // added here rather than by AddNotifyService. FakeNotifyDeliveryStatusClient is always
        // registered as a concrete type, database-backed and stateless, so
        // ResolvedNotifyDeliveryStatusClient can fall back to it whenever no real key is
        // currently effective — not only when this environment defaults to the fake.
        services.AddScoped<FakeNotifyDeliveryStatusClient>();
        services.AddScoped<INotifyDeliveryStatusClient, ResolvedNotifyDeliveryStatusClient>();

        // The notification module's own services. Registered explicitly for the same reason as the
        // analytics sinks above — the worker opts out of the shared persistence bundle, so anything
        // it needs from that layer is named here rather than arriving by accident.
        // Nothing in the worker hashes a recipient today, but the registration sits with the
        // notifications module (see RecipientHashingRegistration) so a later worker caller can
        // never hit a missing-registration crash.
        services.AddNotificationRecipientHashing();
        services.AddNotifyServiceSettingsStore();
        services.AddScoped<IEmailTemplateService, EmailTemplateService>();
        services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
        services.AddScoped<INotificationOutbox, NotificationOutbox>();
        services.AddScoped<ISubscriptionReader, SubscriptionReader>();
        services.AddScoped<IDeliveryStatusReconciler, DeliveryStatusReconciler>();
        services.AddScoped<IPageNodeService, PageNodeService>();
        services.AddScoped<IPageNodeRepository, PageNodeRepository>();
        // INotificationMailer is registered by AddNotifyService, above, alongside the INotifyEmailClient
        // it needs — so the worker can never end up with a mailer but no client to send through.

        // When Zendesk:UseFake is set the real Zendesk service is replaced with a fake that captures
        // "created" tickets into the shared dev outbox table, so the rules-engine pipeline can be
        // driven and observed without a real Zendesk. The flag defaults to true so a fresh dev or
        // test environment never pushes to real Zendesk; setting it to false routes to the real
        // client. Gated on configuration rather than the environment name because the test site also
        // runs as Development.
        ZendeskServiceRegistration.ConfigureFakeZendesk(services, configuration);

        // The worker only needs the rules-engine pieces from the Application layer, not the
        // portal's full service graph (which depends on web-only collaborators).
        services.AddSingleton<IRulesEngine, RulesEngine>();
        services.AddSingleton<IRuleContextMapper, RuleContextMapper>();
        services.AddSingleton<RuleSetValidator>();

        services.AddRulesProvider(configuration);

        services.AddHostedService<RulesConsumer>();
        services.AddHostedService<ZendeskConsumer>();
        services.AddHostedService(sp =>
            new DlqRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<DlqRetentionJob>>()));
        services.AddHostedService(sp =>
            new MetricsRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<MetricsRetentionJob>>()));
        services.AddHostedService(sp =>
            new SearchAnalyticsRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<SearchAnalyticsRetentionJob>>()));
        services.AddHostedService(sp =>
            new ContentStagingSessionRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<ContentStagingSessionRetentionJob>>()));

        // Drains the notification outbox. Lives here rather than in the web app: a fan-out in a
        // request-serving process competes with requests for threads and dies with the pod, whereas
        // this loop's only job is to empty a table and a restart resumes from the rows. Both worker
        // replicas run it safely — the claim is FOR UPDATE SKIP LOCKED.
        services.AddHostedService(sp =>
            new NotificationOutboxJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationOutboxJob>>()));

        // Polls Notify for delivery outcomes and suppresses addresses that prove undeliverable.
        // Registered after the outbox job so a send is always at least attempted before anything
        // asks Notify how it landed.
        services.AddHostedService(sp =>
            new NotificationStatusReconcileJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationStatusReconcileJob>>()));

        services.AddWorkerHealthChecks();

        return services;
    }
}
