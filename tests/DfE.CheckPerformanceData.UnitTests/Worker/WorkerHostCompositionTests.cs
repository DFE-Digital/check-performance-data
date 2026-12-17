using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Infrastructure.RulesEngine;
using DfE.CheckPerformanceData.RulesEngineWorker;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.UnitTests.Worker;

// The worker's own composition mirror of WebHostCompositionTests: calls AddWorkerServices and
// AddWorkerHealthChecks — the exact same extension methods RulesEngineWorker/Program.cs
// calls — against ValidateOnBuild + ValidateScopes. Program.cs and this test calling the
// same method is what keeps them from drifting apart: there is nothing left here to
// hand-copy out of sync, including the AddHostedService registrations. The worker opts out
// of the shared persistence bundle and re-registers what it needs by hand (see the comments
// in WorkerServiceExtensions), which is exactly the kind of duplication a
// future change can drift out of sync on — a dependency the mailer needs that only the web
// host's registration chain supplies would otherwise crash-loop this process alone, past a
// gate that never builds the worker's own DI graph.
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
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyRuntime>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyDeliveryStatusClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyAcceptedLookup>());
        // A singleton, so the singleton journey sender can record through it: resolved from the
        // root here, where scope validation would catch it capturing a scoped context.
        Assert.NotNull(provider.GetRequiredService<IEmailLog>());
    }

    [Fact]
    public void AddWorkerServices_DoesNotRegisterAStaticNotifyEmailClient()
    {
        using var provider = BuildWorkerServices();

        Assert.Null(provider.GetService<INotifyEmailClient>());
    }

    [Fact]
    public void AddWorkerServices_UsesTheSharedDataProtectionApplicationName()
    {
        // Without an explicit registration in AddWorkerServices, this process gets no
        // Data Protection registration at all when built from a plain ServiceCollection (the
        // implicit registration real deployments see comes from WebApplication.CreateBuilder
        // itself, not from this extension) — and even when a host does supply one implicitly,
        // it takes the default per-process discriminator, which cannot decrypt anything the
        // web host protected. Both must resolve to the one shared name.
        //
        // Built without ConnectionStrings:AzureStorage and without ValidateOnBuild — unlike
        // BuildWorkerServices — because AddCpdDataProtection creates its blob container
        // synchronously, at registration time, the moment a storage connection string is
        // present. Every other test in this file sets a devstore connection string purely so
        // ValidateOnBuild's graph walk doesn't fail IRulesBlobReader's factory, which never
        // dereferences it; DataProtection's registration does dereference it, immediately, so
        // this one assertion is built without either.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerServices(SyntheticConfig(includeAzureStorage: false));
        services.AddWorkerHealthChecks();
        using var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<DataProtectionOptions>>().Value;

        Assert.Equal("check-performance-data", options.ApplicationDiscriminator);
    }

    [Fact]
    public async Task AddWorkerServices_EveryHostedServiceResolves()
    {
        // BlobRulesProvider — both IRulesProvider and, via the factory registration, an
        // IHostedService — only implements IAsyncDisposable, so resolving the hosted services
        // (which constructs it) needs an async-disposed provider.
        await using var provider = BuildWorkerServices();

        var hostedServices = provider.GetServices<IHostedService>().ToList();

        Assert.NotEmpty(hostedServices);

        // Pinned by type rather than count, so a registration silently dropped, duplicated or
        // renamed during a merge fails here instead of leaving the outbox, a retention job or the
        // rules provider quietly un-hosted. Assert.Single(...OfType<T>()) rather than exact set
        // equality, so framework-added services don't break this. AddHostedService itself
        // de-duplicates by implementation type; Single additionally catches a second registration
        // made another way, such as AddSingleton<IHostedService, T>().
        Assert.Single(hostedServices.OfType<RulesConsumer>());
        Assert.Single(hostedServices.OfType<ZendeskConsumer>());
        Assert.Single(hostedServices.OfType<DlqRetentionJob>());
        Assert.Single(hostedServices.OfType<MetricsRetentionJob>());
        Assert.Single(hostedServices.OfType<SearchAnalyticsRetentionJob>());
        Assert.Single(hostedServices.OfType<ContentStagingSessionRetentionJob>());
        Assert.Single(hostedServices.OfType<EmailLogRetentionJob>());
        Assert.Single(hostedServices.OfType<NotificationOutboxJob>());
        Assert.Single(hostedServices.OfType<NotificationDigestJob>());
        Assert.Single(hostedServices.OfType<NotificationStatusReconcileJob>());
        Assert.Single(hostedServices.OfType<UnconfirmedSignupPurgeJob>());
        Assert.Single(hostedServices.OfType<RateLimitPurgeJob>());
        Assert.Single(hostedServices.OfType<SubscriberTokenPurgeJob>());
        Assert.Single(hostedServices.OfType<SendRecipientPurgeJob>());
        Assert.Single(hostedServices.OfType<NotificationHistoryPurgeJob>());
        Assert.Single(hostedServices.OfType<RulesConfigSeeder>());
        Assert.Single(hostedServices.OfType<BlobRulesProvider>());
        // Only present because the synthetic config below sets Notify:UseFake=true, matching every
        // local and test environment default.
        Assert.Single(hostedServices.OfType<NotifyJourneyFallbackWarning>());
    }

    // The worker reads the rate-limit windows from configuration, so its purge waits for the
    // longest window that is really in use, not the default.
    [Fact]
    public void AddWorkerServices_ReadsTheNotificationAbuseWindowsFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(SyntheticConfig())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{NotificationAbuseSettings.SectionName}:SignupWindow"] = "3.00:00:00"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerServices(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromDays(3),
            provider.GetRequiredService<IOptions<NotificationAbuseSettings>>().Value.SignupWindow);
    }

    // The page-change emails go out from this process. The development capture of the console
    // fake writes them to the shared cache, so the web host can read them back. The cache is
    // registered here and resolved only when the capture is on.
    [Fact]
    public void AddWorkerServices_RegistersTheSharedDistributedCache()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkerServices(SyntheticConfig());

        Assert.Contains(services, d => d.ServiceType == typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache));
    }

    [Fact]
    public void AddWorkerServices_TheCaptureIsOff_WithNoHostEnvironment()
    {
        using var provider = BuildWorkerServices();

        Assert.False(provider.GetRequiredService<IDevNotifyCapture>().IsEnabled);
    }

    private static ServiceProvider BuildWorkerServices()
    {
        var configuration = SyntheticConfig();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddWorkerServices(configuration);
        services.AddWorkerHealthChecks();

        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static IConfiguration SyntheticConfig(bool includeAzureStorage = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] =
                "server=localhost;port=5432;database=cypd-composition-test;userid=postgres;password=postgres",
            ["Zendesk:UseFake"] = "true",
            ["ZendeskSettings:Subdomain"] = "",
            ["ZendeskSettings:Domain"] = "",
            ["ZendeskSettings:Email"] = "",
            ["ZendeskSettings:ApiToken"] = "",
            ["Notify:UseFake"] = "true"
        };

        if (includeAzureStorage)
        {
            values["ConnectionStrings:AzureStorage"] =
                "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;QueueEndpoint=http://127.0.0.1:10001/devstoreaccount1;";
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
