using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.AmendmentRequests;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.ClaimsEnrichment;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.Countries;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Journey.Conditions;
using DfE.CheckPerformanceData.Application.Journey.DateRules;
using DfE.CheckPerformanceData.Application.Journey.Validators;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.Search;
using DfE.CheckPerformanceData.Application.WindowManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DfE.CheckPerformanceData.Application;

public static class DependencyManager
{
    public static IServiceCollection AddApplicationDependencies(this IServiceCollection services)
    {
        // The clock every exercise and window gate below reads (#535): UK time, whatever zone the
        // container runs in. Replaced, not TryAdd-ed: ASP.NET's AddAuthentication() has already
        // registered the system clock by the time the web host calls this, and a TryAdd after it
        // does nothing.
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(UkTimeProvider.Instance);

        services.AddScoped<IClaimsEnrichmentService, ClaimsEnrichmentService>();
        services.AddScoped<Dashboard.IOrganisationLoginRecorder, Dashboard.OrganisationLoginRecorder>();
        services.AddScoped<Dashboard.IDashboardService, Dashboard.DashboardService>();
        services.AddScoped<IContentBlockService, ContentBlockService>();
        services.AddScoped<Notifications.IDigestSendTimeTextProvider, Notifications.DigestSendTimeTextProvider>();
        services.AddScoped<IContentBlockSearchService, ContentBlockSearchService>();
        services.AddScoped<HomeBanners.IHomeBannerService, HomeBanners.HomeBannerService>();
        services.AddScoped<ISiteSearchService, SiteSearchService>();
        services.AddScoped<IAdminAccessPolicy, AdminAccessPolicy>();
        services.AddScoped<DefaultAdminAccessSeeder>();
        services.AddScoped<IPageNodeService, PageNodeService>();
        services.AddScoped<Notifications.IOpenSignupSourceCheck, Notifications.OpenSignupSourceCheck>();
        // Media library uploads. The raster cleaner (IRasterImageCleaner) is Skia, registered by the host.
        services.AddSingleton<Media.Upload.IMediaFileCleaner, Media.Upload.MediaFileCleaner>();
        // One gate per process caps how many images are decoded at once (Media:MaxConcurrentProcessing).
        services.AddOptions<Media.MediaProcessingOptions>();
        services.AddSingleton<Media.MediaProcessingGate>();
        // Media serving. The signing key and the renderer are registered by the host.
        services.AddSingleton<Media.Serving.MediaUrlSigner>();
        services.AddSingleton<Media.Serving.IMediaUrlBuilder, Media.Serving.MediaUrlBuilder>();
        services.AddScoped<Media.Serving.IMediaDeliveryService, Media.Serving.MediaDeliveryService>();
        services.AddScoped<Media.Upload.IMediaUploadService, Media.Upload.MediaUploadService>();
        services.AddScoped<Media.IMediaDeletionService, Media.MediaDeletionService>();
        services.AddScoped<Media.Folders.IMediaFolderService, Media.Folders.MediaFolderService>();
        // Moves images embedded in page content as data: URIs into the media library.
        services.AddScoped<Media.Embedded.IEmbeddedImageMover, Media.Embedded.EmbeddedImageMover>();
        services.AddScoped<Media.Reports.IMediaReportService, Media.Reports.MediaReportService>();
        services.AddScoped<Media.Variants.IMediaVariantService, Media.Variants.MediaVariantService>();
        // The Image widget: props checked on save, and image versions resolved once per request.
        services.AddScoped<ContentPages.IWidgetPropsValidator, Media.Widget.ImageWidgetValidator>();
        services.AddScoped<Media.Widget.IMediaVersionResolver, Media.Widget.MediaVersionResolver>();
        services.AddScoped<IPageNodeContentEditor, PageNodeContentEditor>();
        services.AddScoped<DefaultPageNodeSeeder>();
        services.AddScoped<SamplePageNodeSeeder>();
        services.AddScoped<ContentStaging.ManifestContentImporter>();
        services.AddScoped<Analytics.SampleSearchDataSeeder>();
        services.AddScoped<ContentStaging.IContentStagingService, ContentStaging.ContentStagingService>();
        services.AddScoped<ContentStaging.ContentBundleSanitiser>();
        services.AddScoped<ContentStaging.IContentMediaStaging, ContentStaging.ContentMediaStaging>();
        services.AddScoped<IHtmlRenderingService, HtmlRenderingService>();
        services.AddScoped<Settings.ISettingService, Settings.SettingService>();
        services.AddScoped<SiteAssets.ISiteAssetService, SiteAssets.SiteAssetService>();
        services.AddScoped<ILandingPageService, LandingPageService>();
        services.AddScoped<IWindowService, WindowService>();
        // #315: the single place that compares an exercise's dates against the clock. Nothing else
        // in the solution may do that comparison for itself.
        services.AddScoped<ICheckingExerciseService, CheckingExerciseService>();
        services.AddScoped<ICheckingExerciseReleaseService, CheckingExerciseReleaseService>();
        services.AddScoped<ICheckYourPupilDataService, CheckYourPupilDataService>();
        // #317: which next-step options the check-your-pupil-data page may offer, from the open
        // exercises. The exercise-to-options map is domain knowledge, so it is not in the controller.
        services.AddScoped<INextStepsService, NextStepsService>();
        services.AddScoped<IExerciseDisplayService, ExerciseDisplayService>();
        services.AddScoped<IExerciseTabBuilder, ExerciseTabBuilder>();
        services.AddScoped<IJourneyValidationService, JourneyValidationService>();
        services.AddScoped<IRequestService, RequestService>();
        services.AddSingleton<IQuestionFlowService, QuestionFlowService>();
        services.AddScoped<IChangeTypeSelectionService, ChangeTypeSelectionService>();
        services.AddScoped<ICountryService, CountryService>();
        services.AddScoped<IOptionVisibilityService, OptionVisibilityService>();
        services.AddScoped<IQuestionOptionalityService, QuestionOptionalityService>();
        // Registration is load-bearing: OptionVisibilityService and QuestionOptionalityService
        // resolve conditions from the container and treat an unregistered name as false, so a
        // condition named in a flow's visibleWhen without a line here silently hides that option
        // for EVERY school. Guarded by EveryImplementedCondition_IsRegisteredInTheContainer.
        services.AddScoped<IJourneyCondition, SchoolIsIndependentCondition>();
        // AB#304119: needs INotOnRollCollegeListProvider, which the web host registers with the
        // blob clients (AddCpdBlobStorage), beside the hosted service that loads the list.
        services.AddScoped<IJourneyCondition, SchoolIsOnNotOnRollListCondition>();
        services.AddScoped<IJourneyCondition, PupilIsAddBackCondition>();
        services.AddScoped<IJourneyCondition, HasSyllabusCodesForSelectedQualificationCondition>();
        // Date facts for the dateRules in the flow files. An unregistered fact name skips its rule,
        // so a missing line here turns a date check off. Guarded by
        // EveryImplementedDateFact_IsRegisteredInTheContainer.
        services.AddScoped<IJourneyDateFact, CohortStartDateFact>();
        services.AddScoped<IOriginCountryLanguageCapture, OriginCountryLanguageCapture>();
        services.AddScoped<IFormatValidator, DfeNumberFormatValidator>();
        // AB#296648: the cohort-count question. Registration is load-bearing — the journey engine
        // fails OPEN on an unregistered validator name, so a missing line here silently skips the
        // format check rather than throwing anywhere.
        services.AddScoped<IFormatValidator, WholeNumberFormatValidator>();
        // AB#298201: the missing-qualification enquiry's optional NCN field. Same load-bearing
        // registration reason as WholeNumberFormatValidator above.
        services.AddScoped<IFormatValidator, NcnValidator>();
        // Issue 496: the permanent-exclusion DfE-number question's own message. Same load-bearing
        // registration reason as WholeNumberFormatValidator above; a missing line here would
        // silently skip the format check and let a malformed DfE number through.
        services.AddScoped<IFormatValidator, PermanentExclusionDfeNumberFormatValidator>();
        services.AddScoped<IAmendmentRequestsService, AmendmentRequestsService>();
        services.AddScoped<IUrnAmendmentRequestsService, UrnAmendmentRequestsService>();
        services.AddScoped<IBulkSubmissionService, BulkSubmissionService>();
        services.AddScoped<ISubmittedRequestService, SubmittedRequestService>();
        services.AddScoped<IEditAdviceService, EditAdviceService>();
        services.AddScoped<AdminRequests.IAdminRequestsService, AdminRequests.AdminRequestsService>();
        services.AddScoped<WindowManagement.ICloseExerciseService, WindowManagement.CloseExerciseService>();
        services.AddScoped<WindowManagement.IDeleteWindowService, WindowManagement.DeleteWindowService>();
        services.AddScoped<WindowManagement.IDeleteExerciseService, WindowManagement.DeleteExerciseService>();
        // AB#301022: ends an open exercise before its scheduled end. The admin Close action runs
        // this, then ICloseExerciseService above.
        services.AddScoped<WindowManagement.IExerciseEarlyClosureService, WindowManagement.ExerciseEarlyClosureService>();
        // AB#307773: adds, edits and closes early the extensions that give named schools more time.
        services.AddScoped<WindowManagement.Extensions.IExerciseExtensionService, WindowManagement.Extensions.ExerciseExtensionService>();
        // #937: the schools in a window that see sample data, not their real data.
        services.AddScoped<WindowManagement.SampleData.ISampleSchoolService, WindowManagement.SampleData.SampleSchoolService>();
        // AB#302158: runs ICloseExerciseService by itself two hours after an exercise ends. The
        // web host's ExerciseHandOverJob drives it; nothing in a request path calls it.
        services.AddScoped<WindowManagement.IAutomaticExerciseHandOver, WindowManagement.AutomaticExerciseHandOver>();
        // AB#296648: the single derivation of "the second late results file has landed".
        services.AddScoped<ResultsEnquiry.ILateResultsWarning, ResultsEnquiry.LateResultsWarning>();

        services.AddSingleton<Observability.IHealthEvaluator, Observability.HealthEvaluator>();
        services.AddSingleton<Observability.StatusSentenceBuilder>();
        services.AddSingleton<ISearchResultCanonicaliser, SearchResultCanonicaliser>();

        services.AddRulesEngineDependencies();

        return services;
    }

    /// <summary>
    /// The rules-engine subset of the Application layer: pure singletons with no
    /// repository or external-client dependencies. The RulesEngineWorker host calls
    /// this instead of <see cref="AddApplicationDependencies"/> — the full set needs
    /// Persistence repositories, the DfE Sign-in client and the journey blob clients,
    /// which only the Web host registers.
    /// </summary>
    public static IServiceCollection AddRulesEngineDependencies(this IServiceCollection services)
    {
        services.AddSingleton<IRulesEngine, RulesEngine.RulesEngine>();
        services.AddSingleton<IRuleContextMapper, RuleContextMapper>();
        services.AddSingleton<RuleSetValidator>();
        services.AddSingleton<RulesConfig.LookupsValidator>();
        services.AddScoped<RulesConfig.IRulesConfigService, RulesConfig.RulesConfigService>();

        return services;
    }
}
