using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// The regression guard for the bug this ticket fixes: with nothing configured, every host that
// calls AddNotifyService must be able to resolve the full mailer graph. Before this ticket,
// INotifyEmailClient was registered only on the real path while INotificationMailer was registered
// unconditionally by each host — so the fake path built without ever detecting the gap.
public sealed class NotifyServiceCompositionTests
{
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();

    private static IConfiguration FakeConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Notify:UseFake"] = "true" })
            .Build();

    private static IConfiguration RealConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notify:UseFake"] = "false",
                ["Notify:ApiKey"] = "test-key",
                ["Notify:GenericEmailTemplateId"] = ValidTemplateId,
                ["Notify:ServiceLabel"] = "Test service",
                ["NotifyPollySettings:MaxRetryAttempts"] = "3",
                ["NotifyPollySettings:BaseDelayMilliseconds"] = "1000",
                ["NotifyPollySettings:JitterMilliseconds"] = "500"
            })
            .Build();

    [Fact]
    public void FakeMode_NoNotifyConfiguration_EveryServiceAddNotifyServiceRegisters_Resolves()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(FakeConfig());

        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyEmailClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyIdentity>());
    }

    [Fact]
    public void FakeMode_RegistersTheConsoleEmailClient()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(FakeConfig());

        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<INotifyEmailClient>();

        Assert.IsType<DevConsoleNotifyEmailClient>(client);
    }

    [Fact]
    public void FakeMode_IdentityIsFake()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(FakeConfig());

        using var sp = services.BuildServiceProvider();
        var identity = sp.GetRequiredService<INotifyIdentity>();

        Assert.True(identity.IsFake);
    }

    [Fact]
    public void RealMode_CompleteSettings_EveryRegistrationValidatesOnBuild()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(RealConfig());

        // Factories are not invoked by ValidateOnBuild, so no network/NotificationClient key
        // parsing happens here — this only proves every dependency in the graph is registered.
        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.NotNull(sp);
    }

    [Fact]
    public void RealMode_IdentityCarriesTheConfiguredLabel_AndIsNotFake()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(RealConfig());

        using var sp = services.BuildServiceProvider();
        var identity = sp.GetRequiredService<INotifyIdentity>();

        Assert.False(identity.IsFake);
        Assert.Equal("Test service", identity.ServiceLabel);
    }

    [Fact]
    public void Mailer_IsRegisteredByAddNotifyService_SoEveryHostGetsItWithItsClient()
    {
        var fake = new ServiceCollection();
        fake.AddLogging();
        fake.AddNotifyService(FakeConfig());
        Assert.Contains(fake, d => d.ServiceType == typeof(INotificationMailer));

        var real = new ServiceCollection();
        real.AddLogging();
        real.AddNotifyService(RealConfig());
        Assert.Contains(real, d => d.ServiceType == typeof(INotificationMailer));
    }

    [Fact]
    public void WebNotificationExtensions_DoNotRegisterTheMailerAgain()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(FakeConfig());
        services.AddCpdNotifications(FakeConfig());

        var count = services.Count(d => d.ServiceType == typeof(INotificationMailer));

        Assert.Equal(1, count);
    }
}
