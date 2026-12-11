using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Application.Media.Widget;
using DfE.CheckPerformanceData.Application.Media.Serving;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Builder;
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
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.ResultIssue;

// Renders Views/ResultIssue/Index.cshtml through the real Razor view engine to prove the
// late-results guidance reaches the screen open, not just that the source carries the attribute.
public sealed class ResultIssueGuidanceRenderTests
{
    [Fact]
    public async Task The_guidance_panel_renders_open()
    {
        var html = await RenderAsync();

        var detailsStart = html.IndexOf("<details class=\"govuk-details", StringComparison.Ordinal);
        Assert.True(detailsStart >= 0, "the guidance must render as a <details> element");
        var openingTag = html[detailsStart..html.IndexOf('>', detailsStart)];

        Assert.Matches(@"<details[^>]*\sopen(?:\s|$)", openingTag);
        Assert.Contains("govuk-details__summary", html);
    }

    private static async Task<string> RenderAsync()
    {
        var blocks = Substitute.For<IContentBlockService>();
        blocks.EnsureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => new ContentBlockDto
            {
                Key = call.ArgAt<string>(0),
                Value = call.ArgAt<string>(2)
            });

        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddCpdGovUkFrontend();
                    services.AddSingleton(blocks);
                    services.AddSingleton(Substitute.For<IEstablishmentViewContext>());
                    services.AddSingleton(Substitute.For<IMediaVersionResolver>());
                    services.AddSingleton(Substitute.For<IMediaUrlBuilder>());
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                        endpoints.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}"));
                });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var routeData = new RouteData(new RouteValueDictionary
        {
            ["controller"] = "ResultIssue",
            ["action"] = "Index"
        });
        // The page's back link uses asp-action. Without a router the UrlHelper throws; an empty
        // collection makes it return no path, which is all this markup check needs.
        routeData.Routers.Add(new RouteCollection());
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.GetView(null, "~/Views/ResultIssue/Index.cshtml", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate the ResultIssue view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var model = new ResultIssueViewModel
        {
            WindowId = Guid.NewGuid(),
            WindowType = CheckingWindowType.Post16
        };
        var dictionary = new ViewDataDictionary<ResultIssueViewModel>(
            new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };

        var tempData = new TempDataDictionary(httpContext, tempDataProvider);

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, dictionary, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);

        return writer.ToString();
    }
}
