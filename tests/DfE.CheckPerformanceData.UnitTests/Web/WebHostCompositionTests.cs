using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Analytics;
using DfE.CheckPerformanceData.Web.Logging;
using DfE.CheckPerformanceData.Web.Notify;
using DfE.CheckPerformanceData.Web.Seeding;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.UnitTests.Web;

// Builds the Web host by calling AddCpdWebHostServices — the exact same extension method
// Program.cs calls — against a synthetic configuration, with the framework's own
// graph-completeness check (ValidateOnBuild + ValidateScopes) turned on. Program.cs and
// this test calling the same method is what keeps them from drifting apart: there is
// nothing left here to hand-copy out of sync. NotifyServiceCompositionTests already pins
// AddNotifyService in isolation; this catches the class of bug that test cannot see: a
// dependency the mailer (or anything else in the chain) needs that is missing from this
// host's registrations. WorkerHostCompositionTests is this test's sibling for the worker.
//
// Two registrations are deliberately steered away from live infrastructure rather than
// faked out of the chain: ConnectionStrings:AzureStorage is left unset so
// AddCpdDataProtection's blob key-ring setup takes its documented in-memory fallback
// instead of calling Azure while the graph is being built (Azurite-backed coverage of that
// path belongs to the blob-storage integration tests), and Egress:UseDevOutbox is true so
// AddCpdEgress takes the dev-outbox branch instead of requiring a live ZendeskSettings
// host. Because that connection string is unset, the shared BlobServiceClient is replaced
// with one pointed at development storage — constructing it makes no network call — so the
// blob-backed hosted services can still be resolved. Nothing else here is faked.
public sealed class WebHostCompositionTests
{
    [Fact]
    public void AddCpdWebHostServices_EveryRegistrationResolves()
    {
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyRuntime>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IEmailLogResender>());
        // A singleton, so the singleton journey sender can record through it: resolved from the
        // root here, where scope validation would catch it capturing a scoped context.
        Assert.NotNull(app.Services.GetRequiredService<IEmailLog>());
    }

    [Fact]
    public void AddCpdWebHostServices_OpenSignupQueuesOnTheChannelTheBackgroundServiceDrains()
    {
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenSignupService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<SignupConfirmationSender>());
        Assert.Same(
            app.Services.GetRequiredService<SignupConfirmationQueue>(),
            app.Services.GetRequiredService<ISignupConfirmationQueue>());
    }

    // Both services queue the list welcome through the rule service, and neither takes it as
    // optional, so a registration that goes missing fails here rather than dropping every welcome.
    [Fact]
    public void AddCpdWebHostServices_TheServicesThatQueueAListWelcomeResolveWithTheRuleService()
    {
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationRuleService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenSignupService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ISubscriptionService>());
    }

    [Fact]
    public void AddCpdWebHostServices_DoesNotRegisterAStaticNotifyEmailClient()
    {
        using var app = BuildWebHost();

        Assert.Null(app.Services.GetService<INotifyEmailClient>());
    }

    [Fact]
    public void AddCpdWebHostServices_ResolvesTheRecipientHasherAndItsKeyStore()
    {
        // The recipient-hash key is generated and stored encrypted (RecipientHashKeyStore), so
        // there is no "unavailable" host shape to distinguish — this just guards that both
        // pieces resolve.
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRecipientHasher>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RecipientHashKeyStore>());
    }

    [Fact]
    public void AddCpdWebHostServices_UsesTheSharedDataProtectionApplicationName()
    {
        // Guards the Web host's side of the shared key ring: this host already set the name
        // before the registration moved into Infrastructure, and the move must not change it.
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<DataProtectionOptions>>().Value;

        Assert.Equal("check-performance-data", options.ApplicationDiscriminator);
    }

    [Fact]
    public void AddCpdWebHostServices_EveryHostedServiceResolves()
    {
        using var app = BuildWebHost();

        var hostedServices = app.Services.GetServices<IHostedService>().ToList();

        Assert.NotEmpty(hostedServices);

        // Pinned by type rather than count, so a hosted-service registration silently dropped,
        // duplicated or renamed during a merge fails here instead of the search event writer, the
        // app-log writer or the qualification-reference seeder quietly going un-hosted.
        // Assert.Single(...OfType<T>()) rather than exact set equality, so framework-added services
        // don't break this. AddHostedService itself de-duplicates by implementation type; Single
        // additionally catches a second registration made another way, such as
        // AddSingleton<IHostedService, T>(). ZendeskCredentialWarning and the rules-provider jobs are
        // not asserted: the synthetic config steers the former away (see the class comment) and the
        // latter is worker-only.
        Assert.Single(hostedServices.OfType<NotificationBackgroundService>());
        Assert.Single(hostedServices.OfType<SignupConfirmationBackgroundService>());
        Assert.Single(hostedServices.OfType<SearchEventWriter>());
        Assert.Single(hostedServices.OfType<QualificationReferenceSeedingService>());
        Assert.Single(hostedServices.OfType<DatabaseLogWriter>());
        Assert.Single(hostedServices.OfType<NotOnRollCollegeListService>());
        // Only present because the synthetic config below sets Notify:UseFake=true, matching every
        // local and test environment default.
        Assert.Single(hostedServices.OfType<NotifyJourneyFallbackWarning>());
    }

    private static WebApplication BuildWebHost(
        string environmentName = "Development", bool? devToolsEnabled = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environmentName
        });

        // Replace every default configuration source (appsettings*.json, environment
        // variables, command line) with the synthetic values below. Without this, the
        // Web project's own appsettings.json — copied into this test project's output
        // directory as a transitive Content item — is picked up as well, silently
        // reintroducing the live AzureStorage connection string this test deliberately
        // avoids (see the class comment).
        builder.Configuration.Sources.Clear();
        var config = SyntheticConfig();
        if (devToolsEnabled is { } flag) config[SettingKeys.DevToolsEnabled] = flag ? "true" : "false";
        builder.Configuration.AddInMemoryCollection(config);

        // The same check ASPNETCORE_ENVIRONMENT=Development already turns on for every
        // deployed pod, made explicit and deterministic here rather than relying on the
        // framework's environment-name convention.
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.AddCpdWebHostServices();

        // Registered last so it wins over AddCpdBlobStorage's client, which cannot be built from
        // the unset connection string (see the class comment).
        builder.Services.AddSingleton(new BlobServiceClient("UseDevelopmentStorage=true"));

        return builder.Build();
    }

    private static Dictionary<string, string?> SyntheticConfig() => new()
    {
        ["ConnectionStrings:Postgres"] =
            "server=localhost;port=5432;database=cypd-composition-test;userid=postgres;password=postgres",
        ["DfeSignIn:BaseUrl"] = "https://example.invalid/",
        ["DfeSignIn:ClientId"] = "CheckPerformanceData",
        ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
        ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret-either-long-enough",
        ["DfeSignIn:Audience"] = "signin.education.gov.uk",
        ["DfeSignIn:MetadataAddress"] = "https://example.invalid/.well-known/openid-configuration",
        ["Zendesk:UseFake"] = "true",
        ["Egress:UseDevOutbox"] = "true",
        ["Notify:UseFake"] = "true"
    };
}
