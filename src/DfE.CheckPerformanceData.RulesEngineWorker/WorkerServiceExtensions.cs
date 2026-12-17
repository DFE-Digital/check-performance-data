using Community.Microsoft.Extensions.Caching.PostgreSql;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.ContentStaging;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Logging;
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
using DfE.CheckPerformanceData.Persistence.ContentStaging;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Persistence.Observability;
using DfE.CheckPerformanceData.Persistence.Repositories;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using DfE.CheckPerformanceData.RulesEngineWorker.Zendesk;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.RulesEngineWorker;

/// <summary>
/// The worker's whole service graph, out of the top-level <c>Program</c> so a test can build the
/// container the worker actually runs with. The maintenance jobs resolve their collaborators from
/// a fresh scope on each tick, not through their constructors, so a missing registration passes
/// host startup and only surfaces as an error logged once an hour (#354's session store did
/// exactly that). Building this container in a test is what catches it.
/// </summary>
public static class WorkerServiceExtensions
{
    public static IServiceCollection AddWorkerServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<QueueOptions>(configuration.GetSection("QueueOptions"));
        services.AddScoped<IQueueService, PostgresQueueService>();
        services.AddScoped<IQueueAdminService, QueueAdminService>();

        services.AddScoped<ISettingRepository, SettingRepository>();
        services.AddScoped<ISettingService, SettingService>();
        services.AddScoped<IDeadLetterAlertThrottle, DeadLetterAlertThrottle>();

        services.AddScoped<IMetricsSink, DbMetricsSink>();
        services.AddScoped<IAppLogRepository, AppLogRepository>();
        services.AddOptions<AppLogRetentionOptions>()
            .Bind(configuration.GetSection(AppLogRetentionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        // Search analytics retention: the events sink + the messages service are the two purge
        // dependencies of SearchAnalyticsRetentionJob below. Registered sibling to IMetricsSink
        // rather than through AddPersistenceDependencies — the worker deliberately opts out of
        // the shared registration bundle so its manual DbContext registration (lines below) is
        // the single source of truth.
        services.AddScoped<ISearchAnalyticsSink, DbSearchAnalyticsSink>();
        services.AddScoped<ISearchMessageService, DbSearchMessageService>();
        // ContentStagingSessionRetentionJob's purge dependency, for the same reason.
        services.AddScoped<IContentStagingSessionStore, ContentStagingSessionStore>();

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
        // strict its configuration has to be. With the fake selected — the default, so that a fresh dev
        // or test environment never pushes to real Zendesk — blank settings are expected rather than an
        // error, and demanding them would stop the worker starting in exactly the environment the fake
        // exists to serve. The consumers and the retention jobs share this process, so that is all of
        // them, over an integration none of them is using.
        services.AddZendeskApiClient(
            configuration,
            requireRealClient: !ZendeskServiceRegistration.ShouldUseFake(configuration));
        services.AddInfrastructureDependencies(configuration);
        // Contact us tickets that Zendesk did not accept at submit time. Zendesk:UseFake selects
        // the dev outbox or the real Zendesk, as for the change request tickets.
        services.AddContactTicketSending(configuration);
        services.AddNotifyService(configuration);

        // The same PostgreSQL cache table the web host uses for its session store. Only the
        // development capture of the console fake uses it here: it writes the page-change emails
        // this process sends, and the web host reads them back. The cache is built only when the
        // capture is on, so a host with the capture off never touches the table.
        services.AddDistributedPostgreSqlCache(options =>
        {
            options.ConnectionString = configuration.GetConnectionString("Postgres");
            options.SchemaName = "public";
            options.TableName = "session_cache";
            options.CreateInfrastructure = true;
        });

        // The delivery-status reader is worker-only (the web host never polls Notify), so it is
        // added here rather than by AddNotifyService. FakeNotifyDeliveryStatusClient is always
        // registered as a concrete type, database-backed and stateless, so
        // RoutingNotifyDeliveryStatusClient can route a send's mocked rows to it regardless of
        // whether this environment defaults to the fake.
        services.AddScoped<FakeNotifyDeliveryStatusClient>();
        services.AddScoped<INotifyDeliveryStatusClient, RoutingNotifyDeliveryStatusClient>();
        // Scoped, so one outbox pass reads each client reference from Notify once.
        services.AddScoped<INotifyAcceptedLookup, NotifyAcceptedLookup>();

        // The notification module's own services. Registered explicitly for the same reason as the
        // analytics sinks above — the worker opts out of the shared persistence bundle, so anything
        // it needs from that layer is named here rather than arriving by accident.
        // Nothing in the worker hashes a recipient today, but the registration sits with the
        // notifications module (see RecipientHashingRegistration) so a later worker caller can
        // never hit a missing-registration crash.
        services.AddNotificationRecipientHashing();
        services.AddNotifyServiceSettingsStore();
        services.AddEmailLog();
        services.AddScoped<IEmailTemplateService, EmailTemplateService>();
        services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
        services.AddScoped<INotificationOutbox, NotificationOutbox>();
        services.AddScoped<INotificationDigestGatherer, NotificationDigestGatherer>();
        services.AddScoped<INotificationEmailComposer, PageChangedEmailComposer>();
        services.AddScoped<IListWelcomeDetailsReader, DfE.CheckPerformanceData.Persistence.Notifications.ListWelcomeDetailsReader>();
        services.AddScoped<INotificationEmailComposer, ListWelcomeEmailComposer>();
        services.AddScoped<IDigestItemReader, DfE.CheckPerformanceData.Persistence.Notifications.DigestItemReader>();
        services.AddScoped<INotificationEmailComposer, DailyDigestEmailComposer>();
        services.AddScoped<INotificationEmailComposer, WeeklyDigestEmailComposer>();
        services.AddScoped<IUnconfirmedSignupPurgeService, UnconfirmedSignupPurgeService>();
        services.AddScoped<IRateLimitPurgeService, RateLimitPurgeService>();
        services.AddScoped<ISubscriberTokenPurgeService, SubscriberTokenPurgeService>();
        services.AddScoped<ISendRecipientPurgeService, SendRecipientPurgeService>();
        services.AddScoped<INotificationHistoryPurgeService, NotificationHistoryPurgeService>();
        services.AddScoped<ILapsedSubscriberPurgeService, LapsedSubscriberPurgeService>();
        services.Configure<NotificationAbuseSettings>(
            configuration.GetSection(NotificationAbuseSettings.SectionName));
        services.AddScoped<ISubscriptionReader, SubscriptionReader>();
        services.AddScoped<IDeliveryStatusReconciler, DeliveryStatusReconciler>();
        services.AddScoped<IPageNodeService, PageNodeService>();
        services.AddScoped<IPageNodeRepository, PageNodeRepository>();
        // INotificationMailer is registered by AddNotifyService, above, alongside the INotifyEmailClient
        // it needs — so the worker can never end up with a mailer but no client to send through.

        // When Zendesk:UseFake is set the real Zendesk service is replaced with a fake that captures
        // "created" tickets into the shared dev outbox table, so the rules-engine pipeline can be
        // driven and observed without a real Zendesk. The flag defaults to true so a fresh dev or test
        // environment never pushes to real Zendesk; setting it to false routes to the real client.
        // Gated on configuration rather than the environment name because the test site also runs as
        // Development.
        ZendeskServiceRegistration.ConfigureFakeZendesk(services, configuration);

        // The worker only needs the rules-engine pieces from the Application layer, not the
        // portal's full service graph (which depends on web-only collaborators).
        services.AddSingleton<IRulesEngine, RulesEngine>();
        services.AddSingleton<IRuleContextMapper, RuleContextMapper>();
        services.AddSingleton<RuleSetValidator>();
        services.AddSingleton<DfE.CheckPerformanceData.Application.RulesConfig.LookupsValidator>();

        services.AddRulesProvider(configuration);

        services.AddHostedService<RulesConsumer>();
        services.AddHostedService<ZendeskConsumer>();
        services.AddHostedService<ContactConsumer>();
        services.AddHostedService(sp =>
            new DlqRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<DlqRetentionJob>>()));
        services.AddHostedService(sp =>
            new MetricsRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<MetricsRetentionJob>>()));
        services.AddHostedService(sp =>
            new AppLogRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<AppLogRetentionJob>>()));
        services.AddHostedService(sp =>
            new SearchAnalyticsRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<SearchAnalyticsRetentionJob>>()));
        services.AddHostedService(sp =>
            new ContentStagingSessionRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<ContentStagingSessionRetentionJob>>()));
        services.AddHostedService(sp =>
            new EmailLogRetentionJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<EmailLogRetentionJob>>()));
        services.AddHostedService(sp =>
            new UnconfirmedSignupPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<UnconfirmedSignupPurgeJob>>()));
        services.AddHostedService(sp =>
            new RateLimitPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<RateLimitPurgeJob>>()));
        services.AddHostedService(sp =>
            new SubscriberTokenPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<SubscriberTokenPurgeJob>>()));
        services.AddHostedService(sp =>
            new SendRecipientPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<SendRecipientPurgeJob>>()));
        services.AddHostedService(sp =>
            new NotificationHistoryPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationHistoryPurgeJob>>()));
        services.AddHostedService(sp =>
            new LapsedSubscriberPurgeJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<LapsedSubscriberPurgeJob>>()));

        // Drains the notification outbox. Lives here rather than in the web app: a fan-out in a
        // request-serving process competes with requests for threads and dies with the pod, whereas
        // this loop's only job is to empty a table and a restart resumes from the rows. Both worker
        // replicas run it safely — the claim is FOR UPDATE SKIP LOCKED.
        services.AddHostedService(sp =>
            new NotificationOutboxJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationOutboxJob>>()));

        // Queues the daily and weekly summaries from the page changes held for them. It only writes
        // rows; the outbox job above sends them.
        services.AddHostedService(sp =>
            new NotificationDigestJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationDigestJob>>()));

        // Polls Notify for delivery outcomes and suppresses addresses that prove undeliverable.
        // Registered after the outbox job so a send is always at least attempted before anything
        // asks Notify how it landed.
        services.AddHostedService(sp =>
            new NotificationStatusReconcileJob(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<NotificationStatusReconcileJob>>()));

        return services;
    }
}
