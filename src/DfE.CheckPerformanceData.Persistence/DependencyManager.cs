using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.Countries;
using DfE.CheckPerformanceData.Application.HomeBanners;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Persistence.Repositories;
using DfE.CheckPerformanceData.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Persistence;

public static class DependencyManager
{
    public static IServiceCollection AddPersistenceDependencies(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<PortalDbContext>(options =>
        {
            var connectionString = configuration.GetConnectionString("Postgres");

            options
                .UseNpgsql(connectionString, sqlOptions =>
                {
                    sqlOptions.EnableRetryOnFailure();
                    // SingleQuery is EF's default. Setting it explicitly only stops the
                    // MultipleCollectionIncludeWarning on every startup. Queries that need a split
                    // query ask for it with AsSplitQuery().
                    sqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
                })
                .ConfigureWarnings(w => w.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning,
                    // PageNode has a soft-delete filter and PageNodeVersion does not, on purpose:
                    // the repository reads the versions of a deleted page (restore, import). A
                    // matching filter would hide them.
                    Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId
                        .PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
        });

        // Registered unconditionally: the DevDataSeedingOrchestrator (and the admin Danger
        // zone "Reset seed data" action that drives it) is available in every non-Production
        // environment, not just where startup seeding runs. Gating this on the narrower
        // isDevelopmentEnvironment flag left it unresolvable in QA, where the danger zone is
        // live. The seeder is inert until SeedAsync() is called, and its only callers stay
        // gated (startup seedData check + the non-Prod, admin-only danger zone).
        services.AddScoped<DevDataSeeder>();

        // CheckYourPupilDataRepository caches per-school pupil JSON. AddMemoryCache is
        // idempotent, so hosts that already register it (Web) are unaffected.
        services.AddMemoryCache();

        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        services.AddScoped<Application.Settings.ISettingRepository, Repositories.SettingRepository>();
        services.AddScoped<IContentBlockRepository, ContentBlockRepository>();
        services.AddScoped<IHomeBannerRepository, HomeBannerRepository>();
        services.AddScoped<DfE.CheckPerformanceData.Application.Media.IMediaAssetRepository, MediaAssetRepository>();
        services.AddScoped<DfE.CheckPerformanceData.Application.Media.Folders.IMediaFolderRepository, MediaFolderRepository>();
        services.AddScoped<DfE.CheckPerformanceData.Application.Media.Embedded.IEmbeddedImageStore, EmbeddedImageStore>();
        services.AddScoped<DfE.CheckPerformanceData.Application.Media.Reports.IMediaReportStore, MediaReportStore>();
        services.AddScoped<Application.ContentStaging.IContentStagingLock,
                           ContentStaging.PostgresContentStagingLock>();
        // AB#302158: only one web pod at a time runs the automatic exercise hand-over.
        services.AddScoped<Application.WindowManagement.IExerciseHandOverLock,
                           Locking.PostgresExerciseHandOverLock>();
        services.AddScoped<Application.ContentStaging.IContentStagingSessionStore,
                           ContentStaging.ContentStagingSessionStore>();
        services.AddScoped<ILandingPageRepository, LandingPageRepository>();
        services.AddScoped<IWindowRepository, WindowRepository>();
        services.AddScoped<IExerciseExtensionRepository, ExerciseExtensionRepository>();
        services.AddScoped<Application.WindowManagement.SampleData.ISampleSchoolRepository, SampleSchoolRepository>();
        services.AddScoped<IWindowDeletionRepository, WindowDeletionRepository>();
        services.AddScoped<IExerciseDeletionRepository, ExerciseDeletionRepository>();
        services.AddScoped<ICheckingDataCatalogue, CheckingDataCatalogue>();
        services.AddScoped<ICheckingExerciseDefinitionRepository, CheckingExerciseDefinitionRepository>();
        services.AddScoped<ICheckingExerciseStorageResolver, CheckingExerciseStorageResolver>();
        services.AddScoped<ICheckYourPupilDataRepository, CheckYourPupilDataRepository>();
        services.AddScoped<IRequestRepository, RequestRepository>();
        services.AddScoped<Application.AdminRequests.IAdminRequestsRepository,
            Repositories.AdminRequestsRepository>();
        services.AddScoped<Application.Egress.IEgressRunRepository, Repositories.EgressRunRepository>();
        services.AddScoped<Application.Audit.IAuditLogRepository, Repositories.AuditLogRepository>();
        // AB#302158: the audit row for a hand-over the service ran by itself.
        services.AddScoped<Application.Audit.IWindowAdminAuditWriter, Repositories.WindowAdminAuditWriter>();
        services.AddScoped<ICountryRepository, CountryRepository>();
        services.AddScoped<Application.Dashboard.IOrganisationLoginRepository, Repositories.OrganisationLoginRepository>();
        services.AddScoped<Application.Dashboard.IDashboardRequestRepository, Repositories.DashboardRequestRepository>();
        services.AddScoped<Application.RulesConfig.IRulesConfigVersionRepository,
            Repositories.RulesConfigVersionRepository>();
        services.AddScoped<Application.PageTree.IPageNodeRepository, Repositories.PageNodeRepository>();
        services.AddScoped<Application.Admin.IAdminSectionAccessRepository, Repositories.AdminSectionAccessRepository>();
        services.AddScoped<Application.Logging.IAppLogRepository, Repositories.AppLogRepository>();
        services.AddScoped<Application.Observability.IMetricsQueryService,
            Observability.MetricsQueryService>();
        services.AddScoped<Application.Observability.IMetricsSink,
            Observability.DbMetricsSink>();
        services.AddScoped<Application.Observability.IShareTokenService,
            Observability.ShareTokenService>();

        services.AddScoped<Application.Notifications.ISubscriptionReader,
            Notifications.SubscriptionReader>();

        services.AddScoped<Application.Notifications.ISubscriptionService,
            Notifications.SubscriptionService>();

        services.AddScoped<Application.Notifications.IPageFollowWelcomeService,
            Notifications.PageFollowWelcomeService>();

        services.AddScoped<Application.Notifications.ISubscriberTokenService,
            Notifications.SubscriberTokenService>();

        services.AddScoped<Application.Notifications.IRateLimiter,
            Notifications.PostgresRateLimiter>();

        services.AddScoped<Application.Notifications.IOpenSignupService,
            Notifications.OpenSignupService>();
        services.AddScoped<Application.Notifications.ISignupConfirmationGate,
            Notifications.SignupConfirmationGate>();
        services.AddScoped<Application.Notifications.ITokenPreferencesService,
            Notifications.TokenPreferencesService>();

        services.AddScoped<Application.Notifications.ISubscriberReconciler,
            Notifications.SubscriberReconciler>();

        services.AddScoped<Application.Notifications.IEmailTemplateService,
            Notifications.EmailTemplateService>();

        services.AddScoped<Application.Notifications.INotificationOutbox,
            Notifications.NotificationOutbox>();

        services.AddScoped<Application.Notifications.INotificationDigestGatherer,
            Notifications.NotificationDigestGatherer>();

        services.AddScoped<Application.Notifications.IPagePublishNotifier,
            Notifications.PagePublishNotifier>();

        services.AddScoped<Application.Notifications.IListWelcomeDetailsReader,
            Notifications.ListWelcomeDetailsReader>();
        services.AddScoped<Application.Notifications.INotificationRuleService,
            Notifications.NotificationRuleService>();

        services.AddScoped<Application.Notifications.IMailingListAdminService,
            Notifications.MailingListAdminService>();

        services.AddScoped<Application.Notifications.ISuppressionService,
            Notifications.SuppressionService>();

        services.AddScoped<Application.Notifications.IPageFollowerAdminService,
            Notifications.PageFollowerAdminService>();
        services.AddScoped<Application.Notifications.IMailingListMembershipAdminService,
            Notifications.MailingListMembershipAdminService>();
        services.AddScoped<Application.Notifications.ISubscriberDirectory,
            Notifications.SubscriberDirectory>();

        services.AddScoped<Application.Notifications.ISubscriberErasureService,
            Notifications.SubscriberErasureService>();
        services.AddScoped<Application.Notifications.IUnconfirmedSignupPurgeService,
            Notifications.UnconfirmedSignupPurgeService>();

        services.AddScoped<Application.Notifications.Statistics.INotificationStatsService,
            Notifications.NotificationStatsService>();

        services.AddScoped<Application.Notifications.Statistics.INotificationHealthService,
            Notifications.NotificationHealthService>();

        services.AddScoped<Application.Notifications.INotificationSendHistory,
            Notifications.NotificationSendHistory>();

        services.AddEmailLog();

        services.AddScoped<Application.Analytics.ISearchAnalyticsSink,
            Analytics.DbSearchAnalyticsSink>();
        services.AddScoped<Application.Analytics.ISearchMessageService,
            Analytics.DbSearchMessageService>();
        services.AddScoped<Application.Analytics.ISearchAnalyticsQueryService,
            Analytics.SearchAnalyticsQueryService>();
        services.AddScoped<Application.Analytics.ISampleSearchDataGateway,
            Analytics.DbSampleSearchDataGateway>();

        return services;
    }
}
