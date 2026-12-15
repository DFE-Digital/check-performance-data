using DfE.CheckPerformanceData.RulesEngineWorker;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class WorkerServiceExtensionsOptionsTests
{
    private const string UnusedConnection = "Host=localhost;Database=model-only";
    private const string UnusedStorageConnection = "UseDevelopmentStorage=true";

    private static ServiceProvider BuildContainer(string checkTimeout)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = UnusedConnection,
            ["ConnectionStrings:AzureStorage"] = UnusedStorageConnection,
            ["ZendeskSettings:Subdomain"] = "dfe",
            ["ZendeskSettings:Domain"] = "zendesk",
            [$"{WorkerHealthOptions.SectionName}:{nameof(WorkerHealthOptions.CheckTimeout)}"] = checkTimeout,
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddWorkerServices(config);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_worker_binds_the_configured_check_timeout()
    {
        using var container = BuildContainer("00:00:03");

        var options = container.GetRequiredService<IOptions<WorkerHealthOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(3), options.CheckTimeout);
    }

    [Fact]
    public void The_worker_fails_on_start_when_the_check_timeout_is_out_of_range()
    {
        using var container = BuildContainer("00:00:10");

        Assert.Throws<OptionsValidationException>(
            () => container.GetRequiredService<IStartupValidator>().Validate());
    }
}
