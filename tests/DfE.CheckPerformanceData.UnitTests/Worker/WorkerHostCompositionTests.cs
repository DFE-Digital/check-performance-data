using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.RulesEngineWorker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.UnitTests.Worker;

// The worker's own composition mirror of WebHostCompositionTests: calls
// AddCpdWorkerHostServices — the exact same extension method RulesEngineWorker/Program.cs
// calls — against ValidateOnBuild + ValidateScopes. Program.cs and this test calling the
// same method is what keeps them from drifting apart: there is nothing left here to
// hand-copy out of sync, including the AddHostedService registrations. The worker opts out
// of the shared persistence bundle and re-registers what it needs by hand (see the comments
// in WorkerHostServiceCollectionExtensions), which is exactly the kind of duplication a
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
    public void AddCpdWorkerHostServices_EveryRegistrationResolves()
    {
        using var provider = BuildWorkerServices();

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyEmailClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyIdentity>());
    }

    [Fact]
    public async Task AddCpdWorkerHostServices_EveryHostedServiceResolves()
    {
        // BlobRulesProvider — both IRulesProvider and, via the factory registration, an
        // IHostedService — only implements IAsyncDisposable, so resolving the hosted services
        // (which constructs it) needs an async-disposed provider.
        await using var provider = BuildWorkerServices();

        var hostedServices = provider.GetServices<IHostedService>().ToList();

        Assert.NotEmpty(hostedServices);
    }

    private static ServiceProvider BuildWorkerServices()
    {
        var configuration = SyntheticConfig();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddCpdWorkerHostServices(configuration);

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
