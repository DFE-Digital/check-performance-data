using DfE.CheckPerformanceData.Application;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Persistence;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Web.Startup;

// The Web host's whole registration chain, in one place, so Program.cs and
// WebHostCompositionTests call the identical sequence rather than one hand-copying the
// other — a registration added, removed or reordered here shows up in both immediately,
// instead of a test that quietly stops representing the real host.
public static class WebHostServiceCollectionExtensions
{
    public static WebApplicationBuilder AddCpdWebHostServices(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var environment = builder.Environment;

        builder.AddCpdCoreWeb();

        builder.Services
            .AddCpdSettings(configuration)
            .AddDfeApiClient(configuration)
            .AddDfeSignInAuthentication(configuration, environment)
            .AddCpdGovUkFrontend()
            .AddPersistenceDependencies(configuration)
            .AddApplicationDependencies()
            .AddNotifyService(configuration)
            .AddAdminNavEntries(
                includeResetSeedData: !environment.IsProduction(),
                // Same whitelist TestDataController enforces, so the tile and the page it links
                // to appear and disappear together instead of the tile leading to a 404.
                includeSampleSearchData: environment.IsSampleDataAdminEnvironment())
            .AddCpdSearchTelemetry()
            .AddCpdNotifications(configuration)
            .AddCpdAppLogSink(configuration)
            .AddCpdQueue(configuration)
            .AddCpdJourneyAndCmsServices()
            .AddCpdBlobStorage(configuration)
            .AddCpdEgress(configuration, environment)
            .AddZendeskTicketLinks()
            .AddCpdExerciseHandOver(configuration)
            .AddCpdBigQueryAnalytics(configuration);

        builder.AddCpdContactForm();

        builder.AddCpdDevImpersonation();
        builder.AddCpdDataProtection();
        builder.AddCpdSessionStore();

        return builder;
    }
}
