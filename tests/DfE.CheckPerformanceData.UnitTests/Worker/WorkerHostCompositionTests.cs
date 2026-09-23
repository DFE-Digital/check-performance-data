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
using DfE.CheckPerformanceData.Infrastructure.Queue;
using DfE.CheckPerformanceData.Persistence.Analytics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Persistence.Observability;
using DfE.CheckPerformanceData.Persistence.Repositories;
using DfE.CheckPerformanceData.RulesEngineWorker;
using DfE.CheckPerformanceData.RulesEngineWorker.Zendesk;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.UnitTests.Worker;

// The worker's own composition mirror of WebHostCompositionTests: the same registration
// sequence RulesEngineWorker/Program.cs calls, in the same order, against
// ValidateOnBuild + ValidateScopes. The worker opts out of the shared persistence bundle
// and re-registers what it needs by hand (see the comments in Program.cs), which is exactly
// the kind of duplication a future change can drift out of sync on — a dependency the mailer
// needs that only the web host's registration chain supplies would otherwise crash-loop this
// process alone, past a gate that never builds the worker's own DI graph.
//
// ConnectionStrings:AzureStorage is set (unlike the web host's composition test) because
// AddRulesProvider's IRulesBlobReader factory throws outright when it is absent — the
// container reference it builds from that connection string is never dereferenced here, so no
// live Azurite is needed. Zendesk:UseFake mirrors the worker's own
// appsettings.Development.json default.
public sealed class WorkerHostCompositionTests
{
    [Fact]
    public void AddWorkerServices_EveryRegistrationResolves()
    {
        using var provider = BuildWorkerServices();

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyEmailClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyIdentity>());
    }

    private static ServiceProvider BuildWorkerServices()
    {
        var configuration = SyntheticConfig();
        var services = new ServiceCollection();
        services.AddLogging();

        services.Configure<QueueOptions>(configuration.GetSection("QueueOptions"));
        services.AddScoped<IQueueService, PostgresQueueService>();
        services.AddScoped<IQueueAdminService, QueueAdminService>();

        services.AddScoped<ISettingRepository, SettingRepository>();
        services.AddScoped<ISettingService, SettingService>();

        services.AddScoped<IMetricsSink, DbMetricsSink>();
        services.AddScoped<ISearchAnalyticsSink, DbSearchAnalyticsSink>();
        services.AddScoped<ISearchMessageService, DbSearchMessageService>();

        services.AddSingleton<ICurrentUserService, WorkerCurrentUserService>();
        services.AddDbContext<PortalDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Postgres"),
                sql => sql.EnableRetryOnFailure()));
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());

        services.AddZendeskApiClient(
            configuration,
            requireRealClient: !ZendeskServiceRegistration.ShouldUseFake(configuration));
        services.AddInfrastructureDependencies(configuration);
        services.AddNotifyService(configuration);

        services.AddScoped<IEmailTemplateService, EmailTemplateService>();
        services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
        services.AddScoped<INotificationOutbox, NotificationOutbox>();
        services.AddScoped<ISubscriptionReader, SubscriptionReader>();
        services.AddScoped<IPageNodeService, PageNodeService>();
        services.AddScoped<IPageNodeRepository, PageNodeRepository>();

        ZendeskServiceRegistration.ConfigureFakeZendesk(services, configuration);

        services.AddSingleton<IRulesEngine, RulesEngine>();
        services.AddSingleton<IRuleContextMapper, RuleContextMapper>();
        services.AddSingleton<RuleSetValidator>();

        services.AddRulesProvider(configuration);

        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static IConfiguration SyntheticConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "server=localhost;port=5432;database=cypd-composition-test;userid=postgres;password=postgres",
                ["ConnectionStrings:AzureStorage"] =
                    "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;QueueEndpoint=http://127.0.0.1:10001/devstoreaccount1;",
                ["Zendesk:UseFake"] = "true",
                ["ZendeskSettings:Subdomain"] = "",
                ["ZendeskSettings:Domain"] = "",
                ["ZendeskSettings:Email"] = "",
                ["ZendeskSettings:ApiToken"] = "",
                ["Notify:UseFake"] = "true"
            })
            .Build();
}
