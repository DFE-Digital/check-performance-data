using System;
using System.Collections.Generic;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.QuestionFlow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class BlobStorageExtensions
{
    public static IServiceCollection AddCpdBlobStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(_ =>
            new BlobServiceClient(configuration.GetConnectionString("AzureStorage")));

        // The storage browser's deny-list. Bound rather than hard-coded so an environment can add
        // a secret container without a release; the built-in default already covers the keyring,
        // so an environment that binds nothing is still protected.
        services.Configure<StorageBrowserOptions>(
            configuration.GetSection(StorageBrowserOptions.SectionName));

        services.AddSingleton<IReadOnlyDictionary<string, BlobServiceClient>>(_ =>
        {
            var clients = new Dictionary<string, BlobServiceClient>();
            var appConn = configuration.GetConnectionString("AzureStorage");
            if (!string.IsNullOrEmpty(appConn))
                clients["app"] = new BlobServiceClient(appConn);
            // The LDS interface account: LDS uploads ingress files here and downloads egress files
            // (container cypmd, folder extracts_input) from here, so both use this one client.
            var ingressConn = configuration.GetConnectionString("IngressStorage");
            if (!string.IsNullOrEmpty(ingressConn))
                clients["ingress"] = new BlobServiceClient(ingressConn);
            return clients;
        });
        services.Configure<Infrastructure.RulesEngine.BlobRulesProviderOptions>(
            configuration.GetSection(
                Infrastructure.RulesEngine.BlobRulesProviderOptions.SectionName));
        // The UK clock, not the system one (#535): exercise dates are UK wall-clock values and
        // the containers run on UTC.
        services.TryAddSingleton<TimeProvider>(UkTimeProvider.Instance);
        services.AddScoped<
            Application.RulesConfig.IRulesConfigStore,
            Infrastructure.RulesEngine.BlobRulesConfigStore>();
        // Lets the dev-data seeding orchestrator self-seed the rules-config blobs in dev/E2E. In
        // deployed environments the rules-engine worker seeds them; that worker isn't part of the
        // local web stack, so without this the admin rules editor 404s on a fresh environment.
        services.AddScoped<Infrastructure.RulesEngine.RulesConfigSeeder>();
        // Question flow configs are read from the release image (Data/QuestionFlows/*.json), not
        // from storage, in every environment. They used to live in the question-flows blob
        // container, which Terraform provisions empty and which only the Development-gated
        // seeding step ever filled — so QA, preproduction and production held whatever had been
        // uploaded by hand, if anything, and a config change did not reach an environment just by
        // deploying. The JSON already ships in the image, so reading it there makes a flow
        // travel with the release that contains it and removes the drift entirely.
        //
        // The trade is that a flow cannot be hotfixed without a redeploy. Nothing edits these at
        // runtime — there is no admin flow editor — so that costs nothing today. Reinstating a
        // storage-backed source means reinstating a seeder that overwrites on every startup,
        // version-gated like RulesConfigSeeder; see docs/technical/journeys/question-flow-deployment.md.
        services.AddSingleton<IQuestionFlowConfigSource>(sp =>
            new FileSystemQuestionFlowClient(
                sp.GetRequiredService<IHostEnvironment>().ContentRootPath));
        services.AddScoped<IRequestBlobClient, RequestBlobClient>();
        services.AddScoped<IRequestStateBlobClient, RequestStateBlobClient>();
        services.AddScoped<IPupilDataBlobClient, PupilDataBlobClient>();
        services.AddScoped<Application.WindowManagement.IWindowBlobStorage, WindowBlobStorage>();
        // AB#296648: the 16-19 exam results the incorrect-grade enquiry journey reads. Registered
        // here as well as in the Infrastructure DependencyManager because the web host builds its
        // blob-client set from this seam and never calls AddInfrastructureDependencies.
        services.AddScoped<Application.ResultsEnquiry.IResultsClient, ResultsBlobClient>();
        // AB#297848: the QualList qualification reference, beside rules.json in the rules-config
        // container. The concrete type is registered too, because the startup seeder needs
        // SeedIfMissingAsync (a seeding concern that has no business on the read interface).
        services.AddScoped<QualificationReferenceBlobClient>();
        services.AddScoped<Application.ResultsEnquiry.IQualificationReferenceClient>(
            sp => sp.GetRequiredService<QualificationReferenceBlobClient>());
        services.AddHostedService<Seeding.QualificationReferenceSeedingService>();
        services.AddHostedService<Seeding.EstablishmentDirectorySeedingService>();
        // AB#304119: the FE colleges that may choose "Not on roll", beside rules.json in the
        // rules-config container. A singleton, because the journey condition reads it on every
        // render without touching storage; the hosted service seeds it and keeps it fresh.
        services.AddSingleton<NotOnRollCollegeListStore>();
        services.AddSingleton<Application.Journey.NotOnRoll.INotOnRollCollegeListProvider>(
            sp => sp.GetRequiredService<NotOnRollCollegeListStore>());
        services.AddHostedService<Seeding.NotOnRollCollegeListService>();
        services.Configure<Application.Media.MediaProcessingOptions>(
            configuration.GetSection(Application.Media.MediaProcessingOptions.SectionName));
        // CMS media library files (originals and renditions) in the cms-media container.
        services.AddSingleton<Application.Media.IMediaBlobStore>(sp =>
            new MediaBlobStore(sp.GetRequiredService<BlobServiceClient>()));
        // Checks and re-encodes uploaded raster images with Skia; the upload service uses it.
        services.AddSingleton<Application.Media.Upload.IRasterImageCleaner, Infrastructure.Media.SkiaRasterImageCleaner>();
        // Makes resized and cropped WebP copies for the public media endpoint.
        services.AddSingleton<Application.Media.Serving.IMediaRenditionRenderer, Infrastructure.Media.SkiaMediaRenditionRenderer>();
        // Signs rendition URLs with a key kept beside the Data Protection key ring, so every replica agrees.
        services.AddSingleton<Application.Media.Serving.IMediaUrlSigningKey>(sp =>
            new Infrastructure.Media.BlobMediaUrlSigningKey(
                sp.GetRequiredService<BlobServiceClient>(),
                sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Infrastructure.Media.BlobMediaUrlSigningKey>>()));
        // #938: the generators that make the rows of the schools that see sample data. A schema
        // names one with x-ingress.sample.
        services.AddSingleton<Infrastructure.Ingress.SampleData.ISampleDataGenerators>(
            new Infrastructure.Ingress.SampleData.SampleDataGenerators(
                Infrastructure.Ingress.SampleData.SampleDataGeneratorCatalogue.All));
        services.AddOptions<IngressValidationOptions>()
            .Bind(configuration.GetSection(IngressValidationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<ICsvSchemaFileProcessor, CsvSchemaFileProcessor>();
        services.AddScoped<IIngressSummaryStore, IngressSummaryStore>();
        // ICheckingDataReader is also registered in the Infrastructure DependencyManager (the
        // worker's bundle); duplicated here for the same reason as IResultsClient above —
        // the web host builds its blob-client set from this seam and never calls
        // AddInfrastructureDependencies. ICheckingExerciseIngress belongs only here: it needs
        // ICheckingExerciseDefinitionRepository (from AddPersistenceDependencies, which the worker
        // opts out of) and ICsvSchemaFileProcessor (registered only in this method).
        services.AddScoped<Application.WindowManagement.ICheckingDataReader, CheckingDataReader>();
        services.AddScoped<ICheckingExerciseIngress, CheckingExerciseIngress>();

        return services;
    }
}
