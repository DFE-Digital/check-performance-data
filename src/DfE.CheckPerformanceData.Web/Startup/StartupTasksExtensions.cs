using System.IO;
using DfE.CheckPerformanceData.Application.ContentStaging;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Seeding;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Seeding;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class StartupTasksExtensions
{
    public static async Task RunCpdStartupTasksAsync(this WebApplication app)
    {
        await app.MigrateDatabaseAsync();

        using (var scope = app.Services.CreateScope())
        {
            // Countries back the country autocomplete and must exist in every environment,
            // including Production. Seeded idempotently and content-aware: a no-op when the table
            // already matches the embedded seed data, a full reseed when the CSV/entries change.
            // Safe to run unconditionally on every startup, unlike the dev-only data seeding below.
            await SeedCountries.ExecuteSeed(scope.ServiceProvider.GetRequiredService<IPortalDbContext>());

            await scope.ServiceProvider.GetRequiredService<DefaultPageNodeSeeder>().SeedAsync();

            // Content the service ships with: the in-app guide "How to use the CMS", and the pages
            // the automated browser tests navigate to. Each file listed in
            // Data/Import/manifest.json is imported, in order, into the environments its entry
            // names. It follows the roots because shipped pages hang off them.
            await scope.ServiceProvider.GetRequiredService<ManifestContentImporter>().RunAsync(
                ManifestContentImporter.FolderIn(app.Environment.ContentRootPath), app.Environment.EnvironmentName);

            // The outbox and publish-and-notify render by template key — a missing row makes the
            // feature silently unusable rather than visibly broken, so this runs unconditionally in
            // every environment, not just Development. Idempotent and never touches an existing row.
            await scope.ServiceProvider
                .GetRequiredService<DfE.CheckPerformanceData.Application.Notifications.IEmailTemplateService>()
                .EnsureSystemTemplatesAsync();
        }

        // Each pod tops up the admin section grants on start. Two pods that start together can both
        // insert the same new grant, and the unique index refuses the second. The seed then runs
        // once more in a new scope, which sees the other pod's rows and skips them.
        await SeedRetryingOnceOnDuplicateAsync(app.Services, services => services
            .GetRequiredService<DfE.CheckPerformanceData.Application.Admin.DefaultAdminAccessSeeder>()
            .SeedIfEmptyAsync());

        // REVIEWED BEHAVIOURAL NOTE (spec): dev seeding moves here from its old position
        // between UseHsts and UseHttpsRedirection. Equivalent because Use...() calls only
        // register handlers — nothing serves requests until app.Run().
        var seedData = app.Environment.IsDevelopment()
            || app.Configuration["SeedDevelopmentData"] == "true";
        if (seedData)
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IDevDataSeedingOrchestrator>().RunAsync();
        }
    }

    /// <summary>
    /// Runs <paramref name="seed"/> in a new scope. When it fails on a unique index, because
    /// another instance inserted the same row first, it runs once more in a fresh scope: the
    /// failed scope's context still tracks the refused rows. A second failure, or any other
    /// failure, is thrown.
    /// </summary>
    public static async Task SeedRetryingOnceOnDuplicateAsync(
        IServiceProvider services, Func<IServiceProvider, Task> seed)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var scope = services.CreateScope();
            try
            {
                await seed(scope.ServiceProvider);
                return;
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (attempt == 1
                && ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
            }
        }
    }
}
