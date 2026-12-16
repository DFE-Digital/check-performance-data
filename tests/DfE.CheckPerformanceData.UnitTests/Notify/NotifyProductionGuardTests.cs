using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Production never runs GOV.UK Notify as the console fake. With the fake, the outbox simulates: a
// real subscriber's row is marked sent and nothing is emailed. So in Production the flag defaults
// to off, an explicit "true" stops the host, and the journey emails need a usable key to start.
// The environment comes from configuration ("environment", which ASPNETCORE_ENVIRONMENT sets), the
// value WebApplication.CreateBuilder gives both hosts.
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
    [InlineData(null, null, true)]
    [InlineData("Development", null, true)]
    [InlineData("Development", "false", false)]
    [InlineData("Production", null, false)]
    [InlineData("production", null, false)]
    [InlineData("Production", "false", false)]
    public void ShouldUseFake_DefaultsToTheFakeExceptInProduction(string? environment, string? useFake, bool expected) =>
        Assert.Equal(expected, NotifyServiceRegistration.ShouldUseFake(Config(environment, useFake)));

    [Fact]
    public void ShouldUseFake_RefusesTheFakeInProduction()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => NotifyServiceRegistration.ShouldUseFake(Config("Production", "true")));

        Assert.Contains("Notify:UseFake", ex.Message);
    }

    [Fact]
    public void AddNotifyService_InProductionWithNoKey_StopsTheHost()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => BaseServices().AddNotifyService(Config("Production", useFake: null)));

        Assert.Contains("Notify:ApiKey", ex.Message);
    }

    [Fact]
    public void AddNotifyService_InProductionWithAMalformedKey_StopsTheHost_WithoutNamingTheKey()
    {
        const string malformed = "not-a-real-key-value";

        var ex = Assert.Throws<InvalidOperationException>(
            () => BaseServices().AddNotifyService(Config("Production", useFake: "false", apiKey: malformed)));

        Assert.DoesNotContain(malformed, ex.Message);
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
