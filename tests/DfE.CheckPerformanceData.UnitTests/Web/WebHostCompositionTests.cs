using DfE.CheckPerformanceData.Application;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Persistence;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.UnitTests.Web;

// Builds the Web host's own registration chain — the same extension-method sequence
// Program.cs calls, in the same order — against a synthetic configuration, with the
// framework's own graph-completeness check (ValidateOnBuild + ValidateScopes) turned on.
// NotifyServiceCompositionTests already pins AddNotifyService in isolation; this catches
// the class of bug that test cannot see: a dependency the mailer (or anything else in this
// chain) needs that one host's registration extensions supply and the other's do not.
// WorkerHostCompositionTests is this test's sibling for the worker.
//
// Two registrations are deliberately steered away from live infrastructure rather than
// faked out of the chain: ConnectionStrings:AzureStorage is left unset so
// AddCpdDataProtection's blob key-ring setup takes its documented in-memory fallback
// instead of calling Azure while the graph is being built (Azurite-backed coverage of that
// path belongs to the blob-storage integration tests), and Zendesk:UseFake is true so
// AddCpdEgress takes the dev-outbox branch instead of requiring a live ZendeskSettings
// host. Nothing else here is faked.
public sealed class WebHostCompositionTests
{
    [Fact]
    public void AddCpdWebServices_EveryRegistrationResolves()
    {
        using var app = BuildWebHost();

        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationMailer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyEmailClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotifyIdentity>());
    }

    private static WebApplication BuildWebHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        // Replace every default configuration source (appsettings*.json, environment
        // variables, command line) with the synthetic values below. Without this, the
        // Web project's own appsettings.json — copied into this test project's output
        // directory as a transitive Content item — is picked up as well, silently
        // reintroducing the live AzureStorage connection string this test deliberately
        // avoids (see the class comment).
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(SyntheticConfig());

        // The same check ASPNETCORE_ENVIRONMENT=Development already turns on for every
        // deployed pod, made explicit and deterministic here rather than relying on the
        // framework's environment-name convention.
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.AddCpdCoreWeb();

        builder.Services
            .AddCpdSettings(builder.Configuration)
            .AddDfeApiClient(builder.Configuration)
            .AddDfeSignInAuthentication(builder.Configuration)
            .AddCpdGovUkFrontend()
            .AddPersistenceDependencies(builder.Configuration)
            .AddApplicationDependencies()
            .AddNotifyService(builder.Configuration)
            .AddAdminNavEntries(includeResetSeedData: true, includeSampleSearchData: true)
            .AddCpdSearchTelemetry()
            .AddCpdNotifications(builder.Configuration)
            .AddCpdAppLogSink(builder.Configuration)
            .AddCpdQueue(builder.Configuration)
            .AddCpdJourneyAndCmsServices()
            .AddCpdBlobStorage(builder.Configuration)
            .AddCpdEgress(builder.Configuration, builder.Environment)
            .AddCpdBigQueryAnalytics(builder.Configuration);

        builder.AddCpdDevImpersonation();
        builder.AddCpdDataProtection();
        builder.AddCpdSessionStore();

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
        ["Notify:UseFake"] = "true"
    };
}
