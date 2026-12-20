using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// The GOV.UK Notify API key is optional in every environment, Production included. An admin can
// enter it on the Email settings page, and the host must start without it. Production never runs
// GOV.UK Notify as the console fake: with the fake and no key, the outbox simulates, so a real
// subscriber's row is marked sent and nothing is emailed. Without the fake, page-change emails
// wait in the queue until a key is added. The environment comes from configuration
// ("environment", which ASPNETCORE_ENVIRONMENT sets), the value both hosts read.
public sealed class NotifyProductionGuardTests
{
    private static readonly string ValidApiKey = $"test-{Guid.NewGuid()}-{Guid.NewGuid()}";

    private static IConfiguration Config(string? environment, string? useFake, string? apiKey = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Notify:GenericEmailTemplateId"] = Guid.NewGuid().ToString(),
            ["NotifyPollySettings:MaxRetryAttempts"] = "3",
            ["NotifyPollySettings:BaseDelayMilliseconds"] = "1000",
            ["NotifyPollySettings:JitterMilliseconds"] = "500"
        };
        if (environment is not null) values[HostDefaults.EnvironmentKey] = environment;
        if (useFake is not null) values["Notify:UseFake"] = useFake;
        if (apiKey is not null) values["Notify:ApiKey"] = apiKey;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static ServiceCollection BaseServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>());
        services.AddScoped(_ => Substitute.For<INotifyServiceSettingsStore>());
        services.AddSingleton(_ => Substitute.For<IEmailLog>());
        return services;
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("", null, false)]
    [InlineData("  ", null, false)]
    [InlineData("Development", null, true)]
    [InlineData("Development", "false", false)]
    [InlineData("Production", null, false)]
    [InlineData("production", null, false)]
    [InlineData("Production", "false", false)]
    public void ShouldUseFake_DefaultsToTheFakeExceptInProductionOrAnUnsetEnvironment(string? environment, string? useFake, bool expected) =>
        Assert.Equal(expected, NotifyServiceRegistration.ShouldUseFake(Config(environment, useFake)));

    [Fact]
    public void ShouldUseFake_InProductionWithTheFakeTurnedOn_IgnoresIt_AndDoesNotStopTheHost() =>
        Assert.False(NotifyServiceRegistration.ShouldUseFake(Config("Production", "true")));

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-real-key-value")]
    public void AddNotifyService_InProductionWithNoUsableKey_StillStarts(string? apiKey)
    {
        var services = BaseServices();
        services.AddNotifyService(Config("Production", useFake: null, apiKey: apiKey));

        using var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetRequiredService<INotifyService>());
    }

    [Fact]
    public void AddNotifyService_InProductionWithAValidKey_UsesTheRealJourneyClient()
    {
        var services = BaseServices();
        services.AddNotifyService(Config("Production", useFake: null, apiKey: ValidApiKey));

        // The real path registers the SDK-backed client; the console fallback does not.
        Assert.Contains(services, d => d.ServiceType == typeof(NotifyEmailClient));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData(null)]
    public void AddNotifyService_OutsideProductionWithNoKey_StillStarts_OnTheConsoleFallback(string? environment)
    {
        var services = BaseServices();
        services.AddNotifyService(Config(environment, useFake: "false"));

        using var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetRequiredService<INotifyService>());
    }
}
