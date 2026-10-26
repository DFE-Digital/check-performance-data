using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Proves that an empty Notify:* section on the real path (UseFake=false) does not throw
// OptionsValidationException when AddNotifyService's registrations are validated — a missing key
// or template id is a runtime banner in the admin area, not a startup failure. That is on top of
// the pieces built on top of it individually tolerating missing configuration (that coverage
// lives in NotifyModeResolverTests and NotifyServiceCompositionTests).
public sealed class NotifyStartupTests
{
    private static ServiceCollection ServicesWith(IConfiguration config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddScoped(_ => Substitute.For<IEmailTemplateService>());
        services.AddScoped(_ => Substitute.For<INotifyServiceSettingsStore>());
        services.AddSingleton(_ => Substitute.For<DfE.CheckPerformanceData.Application.Notifications.IEmailLog>());
        services.AddNotifyService(config);
        return services;
    }

    [Fact]
    public void RealPath_WithNoNotifyConfiguration_StartsAndBuildsBothHosts()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Notify:UseFake"] = "false" })
            .Build();

        var services = ServicesWith(config);

        // ValidateOnBuild walks the whole graph, including IOptions<NotifySettings> — this is
        // exactly what threw OptionsValidationException before the [Required] attributes and the
        // ValidateOnStart() call were removed.
        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyRuntime>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
    }

    [Fact]
    public void FakePath_BindsAnEmptySection()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Notify:UseFake"] = "true" })
            .Build();

        var services = ServicesWith(config);
        using var sp = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
    }
}
