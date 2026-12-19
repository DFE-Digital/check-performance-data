using DfE.CheckPerformanceData.Application.Media.Folders;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.SiteAssets;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Impersonation;
using DfE.CheckPerformanceData.Web.Settings;
using DfE.CheckPerformanceData.Web.Startup;
using GovUk.Frontend.AspNetCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

/// <summary>
/// Renders a whole admin page, meaning the page's own view, its folder's view-start and every
/// layout above it, through the real Razor view engine for a given request path, with the tag
/// manager and session-recording settings switched on. Dependencies the layouts read (navigation,
/// access policy, GOV.UK Notify status) are stubbed to their quietest answers.
/// </summary>
public static class AdminPageRenderer
{
    public static async Task<string> RenderAsync<TModel>(
        string viewPath, TModel model, string requestPath, bool analyticsConsentGranted = true,
        SiteAssetContent? siteAssetContent = null,
        Func<HttpContext, ITempDataDictionary, Task>? beforeRender = null,
        Action<IServiceCollection>? configureServices = null)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly)
                        .AddApplicationPart(typeof(PageTemplateHelper).Assembly);
                    services.AddCpdGovUkFrontend();

                    services.AddSingleton<IOptions<GtmSettings>>(Options.Create(new GtmSettings
                    {
                        Enabled = true, ContainerId = "GTM-TEST123"
                    }));
                    services.AddSingleton<IOptions<ClaritySettings>>(Options.Create(new ClaritySettings
                    {
                        Enabled = true, ProjectId = "clarity-test-project"
                    }));

                    var pageNodes = Substitute.For<IPageNodeService>();
                    pageNodes.GetTreeAsync().Returns([]);
                    services.AddSingleton(pageNodes);

                    var blocks = Substitute.For<IContentBlockService>();
                    blocks.GetAllAsync().Returns([]);
                    services.AddSingleton(blocks);

                    var access = Substitute.For<IAdminAccessPolicy>();
                    access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
                    services.AddSingleton(access);

                    var runtime = Substitute.For<INotifyRuntime>();
                    runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
                        Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
                        TemplateId: null, TemplateIdSource: ValueSource.None,
                        ReplyToId: null, ReplyToIdSource: ValueSource.None,
                        SendingEnabled: true, ServiceLabel: "Test service", ConfiguredValueWarnings: [],
                        DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
                    services.AddSingleton(runtime);

                    // The admin layout links the site-wide custom CSS and JavaScript through a view
                    // component; none is saved here unless a test passes some, so by default it renders nothing.
                    var siteAssets = Substitute.For<ISiteAssetService>();
                    siteAssets.GetAsync().Returns(siteAssetContent ?? new SiteAssetContent("", "", CssEnabled: false, JsEnabled: false));
                    services.AddSingleton(siteAssets);

                    // The admin layout writes the establishment context through a partial that reads
                    // the impersonation session. No session is started here, so it writes nothing.
                    services.AddHttpContextAccessor();
                    services.AddSingleton(Substitute.For<ICurrentUserService>());
                    services.AddSingleton(Substitute.For<IImpersonationSessionStore>());
                    // The admin nav grafts the media library folders under its node.
                    var mediaFolders = Substitute.For<IMediaFolderService>();
                    mediaFolders.GetTreeAsync(Arg.Any<CancellationToken>()).Returns(MediaFolderTree.Empty);
                    services.AddSingleton(mediaFolders);
                    services.AddSingleton(Substitute.For<ICheckYourPupilDataRepository>());
                    services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                    services.AddScoped<ImpersonationSessionService>();
                    configureServices?.Invoke(services);
                });
                web.Configure(_ => { });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        httpContext.Request.Path = requestPath;
        // An endpoint marks the request as endpoint-routed, so Url.Action resolves through the link
        // generator instead of asking for a legacy router.
        httpContext.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(), "test"));
        if (analyticsConsentGranted)
        {
            // Sent URL-encoded, as the browser script stores it.
            httpContext.Request.Headers.Cookie = "cookies_policy=" + Uri.EscapeDataString("{\"analytics\":true}");
        }

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        // A main page, so the folder's view-start assigns the layout exactly as a real request does.
        var view = viewEngine.GetView(executingFilePath: null, viewPath: viewPath, isMainPage: true);
        if (!view.Success)
        {
            throw new InvalidOperationException(
                $"Could not locate view '{viewPath}'. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");
        }

        var viewData = new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };
        var tempData = new TempDataDictionary(httpContext, tempDataProvider);
        if (beforeRender is not null) await beforeRender(httpContext, tempData);

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, viewData, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);

        return writer.ToString();
    }
}
