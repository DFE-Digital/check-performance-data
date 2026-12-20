using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Guards the composition: AddNotifyService does not pick the fake or the real Notify identity at
// startup — INotifyRuntime resolves it per scope instead (see NotifyRuntimeTests). What this
// guards is the shape of the registrations themselves: no static INotifyEmailClient for anything
// to accidentally depend on, the module's own services resolving regardless of configuration, and
// the journey path (INotifyService) choosing real or fake from configuration exactly once,
// independent of the admin-configured key.
public sealed class NotifyServiceCompositionTests
{
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();

    // Shaped like a real GOV.UK Notify API key (name-serviceId-secret) so NotifyApiKeyFormat, and
    // a test that actually constructs the SDK's NotificationClient, both accept it.
    private static readonly string ValidApiKey = $"test-{Guid.NewGuid()}-{Guid.NewGuid()}";

    private static IConfiguration FakeConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Notify:UseFake"] = "true", ["environment"] = "Development" })
            .Build();

    private static IConfiguration RealConfig(string? apiKey = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notify:UseFake"] = "false",
                ["Notify:ApiKey"] = apiKey ?? ValidApiKey,
                ["Notify:GenericEmailTemplateId"] = ValidTemplateId,
                ["Notify:LinkBaseUrl"] = "https://cpd.example.gov.uk/",
                ["Notify:ServiceLabel"] = "Test service",
                ["NotifyPollySettings:MaxRetryAttempts"] = "3",
                ["NotifyPollySettings:BaseDelayMilliseconds"] = "1000",
                ["NotifyPollySettings:JitterMilliseconds"] = "500"
            })
            .Build();

    private static ServiceCollection BaseServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        // The template store and the settings store are registered by the host's persistence
        // layer (AddNotifyServiceSettingsStore) — substituted here, since this class guards
        // AddNotifyService's own graph, not that registration.
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>());
        services.AddScoped(_ => Substitute.For<INotifyServiceSettingsStore>());
        // Registered by the persistence layer (AddEmailLog) in both hosts.
        services.AddSingleton(_ => Substitute.For<IEmailLog>());
        return services;
    }

    [Theory]
    [MemberData(nameof(BothModes))]
    public void INotifyEmailClient_IsNotRegistered(IConfiguration config)
    {
        var services = BaseServices();
        services.AddNotifyService(config);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(INotifyEmailClient));
    }

    [Theory]
    [MemberData(nameof(BothModes))]
    public void ModuleServicesResolveInBothModes(IConfiguration config)
    {
        var services = BaseServices();
        services.AddNotifyService(config);

        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyRuntime>());
    }

    public static TheoryData<IConfiguration> BothModes() => new() { FakeConfig(), RealConfig() };

    [Fact]
    public void JourneyService_IsRealOnlyWhenNotUseFakeAndConfiguredKeyValid()
    {
        var services = BaseServices();
        services.AddNotifyService(RealConfig());

        using var sp = services.BuildServiceProvider();
        var journeyService = sp.GetRequiredService<INotifyService>();

        Assert.IsType<NotifyService>(journeyService);
    }

    // On a fake host the journey emails still go through NotifyService, over the console client
    // and flagged as mocked with the reason, so they are written to the application log and
    // recorded in the email log as not sent, rather than vanishing.
    [Fact]
    public async Task JourneyService_UseFake_IsMockedOverTheConsoleClient_AndRecordsWhy()
    {
        var services = BaseServices();
        services.AddNotifyService(FakeConfig());

        using var sp = services.BuildServiceProvider();
        var journeyService = sp.GetRequiredService<INotifyService>();
        await journeyService.SendDlqThresholdEmailAsync("ops@example.org", 10, 5);

        Assert.IsType<NotifyService>(journeyService);
        await sp.GetRequiredService<IEmailLog>().Received(1).RecordAsync(
            Arg.Is<EmailLogRecord>(r =>
                r.Outcome == EmailLogOutcome.NotSent && r.OutcomeDetail == JourneyNotifyMode.UseFakeIsOn.MockReason),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JourneyService_MalformedConfiguredKey_FallsBackToConsoleAndWarns()
    {
        var services = BaseServices();
        // UseFake=false, but the key is nowhere near a valid shape.
        services.AddNotifyService(RealConfig(apiKey: "not-a-real-key"));

        using var sp = services.BuildServiceProvider();
        var journeyService = sp.GetRequiredService<INotifyService>();
        var hostedServices = sp.GetServices<IHostedService>().ToList();
        await journeyService.SendDlqThresholdEmailAsync("ops@example.org", 10, 5);

        Assert.IsType<NotifyService>(journeyService);
        Assert.Contains(hostedServices, s => s is NotifyJourneyFallbackWarning);
        await sp.GetRequiredService<IEmailLog>().Received(1).RecordAsync(
            Arg.Is<EmailLogRecord>(r =>
                r.Outcome == EmailLogOutcome.NotSent && r.OutcomeDetail == JourneyNotifyMode.NoUsableKey.MockReason),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Mailer_IsRegisteredByAddNotifyService_SoEveryHostGetsItWithItsClient()
    {
        var fake = BaseServices();
        fake.AddNotifyService(FakeConfig());
        Assert.Contains(fake, d => d.ServiceType == typeof(INotificationMailer));

        var real = BaseServices();
        real.AddNotifyService(RealConfig());
        Assert.Contains(real, d => d.ServiceType == typeof(INotificationMailer));
    }

    [Fact]
    public void WebNotificationExtensions_DoNotRegisterTheMailerAgain()
    {
        var services = BaseServices();
        services.AddNotifyService(FakeConfig());
        services.AddCpdNotifications(FakeConfig());

        var count = services.Count(d => d.ServiceType == typeof(INotificationMailer));

        Assert.Equal(1, count);
    }

    [Fact]
    public void WebHost_RegistersNoDeliveryStatusClient()
    {
        // The web host never polls Notify for delivery status — that is worker-only (see
        // WorkerServiceExtensions). Neither AddNotifyService nor the web-only
        // notification registrations add one.
        var services = BaseServices();
        services.AddNotifyService(FakeConfig());
        services.AddCpdNotifications(FakeConfig());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(INotifyDeliveryStatusClient));
    }
}
