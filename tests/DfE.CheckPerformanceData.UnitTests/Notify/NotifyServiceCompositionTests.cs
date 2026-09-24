using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Guards the composition: with nothing configured, every host that calls AddNotifyService must
// resolve the full mailer graph — the email client and the mailer are registered together so
// neither can exist without the other, whichever host calls in and whatever else that host
// registers around it.
public sealed class NotifyServiceCompositionTests
{
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();

    private static IConfiguration FakeConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Notify:UseFake"] = "true" })
            .Build();

    // Shaped like a real GOV.UK Notify API key (name-serviceId-secret) so a test that actually
    // constructs the SDK's NotificationClient — which parses this eagerly — does not fail before
    // reaching what it is testing.
    private static readonly string ValidApiKey = $"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}";

    private static IConfiguration RealConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notify:UseFake"] = "false",
                ["Notify:ApiKey"] = ValidApiKey,
                ["Notify:GenericEmailTemplateId"] = ValidTemplateId,
                ["Notify:LinkBaseUrl"] = "https://cpd.example.gov.uk/",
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
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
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
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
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
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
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
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        services.AddNotifyService(RealConfig());

        // Factories are not invoked by ValidateOnBuild, so no network/NotificationClient key
        // parsing happens here — this only proves every dependency in the graph is registered.
        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.NotNull(sp);
    }

    [Fact]
    public void RealMode_DeliveryStatusClientIsTheSameInstanceAsTheEmailClient()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        services.AddNotifyService(RealConfig());

        using var sp = services.BuildServiceProvider();

        var emailClient = sp.GetRequiredService<INotifyEmailClient>();
        var statusClient = sp.GetRequiredService<INotifyDeliveryStatusClient>();

        Assert.Same(emailClient, statusClient);
    }

    [Fact]
    public void RealMode_IdentityCarriesTheConfiguredLabel_AndIsNotFake()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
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
        fake.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        fake.AddNotifyService(FakeConfig());
        Assert.Contains(fake, d => d.ServiceType == typeof(INotificationMailer));

        var real = new ServiceCollection();
        real.AddLogging();
        real.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        real.AddNotifyService(RealConfig());
        Assert.Contains(real, d => d.ServiceType == typeof(INotificationMailer));
    }

    [Fact]
    public void WebNotificationExtensions_DoNotRegisterTheMailerAgain()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        services.AddNotifyService(FakeConfig());
        services.AddCpdNotifications(FakeConfig());

        var count = services.Count(d => d.ServiceType == typeof(INotificationMailer));

        Assert.Equal(1, count);
    }

    [Fact]
    public void FakeMode_RegistersTheStartupWarning()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        services.AddNotifyService(FakeConfig());

        Assert.Contains(
            services,
            d => d.ServiceType == typeof(IHostedService)
                && d.ImplementationType == typeof(NotifyFakeStartupWarning));
    }

    [Fact]
    public void RealMode_DoesNotRegisterTheStartupWarning()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>()); // the template store is registered by the host's persistence layer
        services.AddNotifyService(RealConfig());

        Assert.DoesNotContain(
            services,
            d => d.ServiceType == typeof(IHostedService)
                && d.ImplementationType == typeof(NotifyFakeStartupWarning));
    }
}
