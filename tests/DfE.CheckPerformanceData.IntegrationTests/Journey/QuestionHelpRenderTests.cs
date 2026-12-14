using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Controllers.Journey;
using DfE.CheckPerformanceData.Web.Startup;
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

namespace DfE.CheckPerformanceData.IntegrationTests.Journey;

// Renders Views/Journey/_Question.cshtml through the real Razor view engine to prove the help
// panel reaches the screen open, not just that the source carries the attribute.
public sealed class QuestionHelpRenderTests
{
    [Fact]
    public async Task A_question_with_help_renders_the_panel_open_and_shows_the_help_text()
    {
        var html = await RenderAsync(Model());

        var detailsStart = html.IndexOf("<details class=\"govuk-details", StringComparison.Ordinal);
        Assert.True(detailsStart >= 0, "the help panel must render as a <details> element");
        var openingTag = html[detailsStart..html.IndexOf('>', detailsStart)];

        Assert.Matches(@"<details[^>]*\sopen(?:\s|$)", openingTag);
        Assert.Contains("How can I find a DfE number?", html);
        Assert.Contains("Get information about schools", html);
        Assert.Contains("govuk-details__summary", html);
    }

    private static QuestionPartialModel Model()
    {
        var question = new Question
        {
            Id = "dfe-number",
            Type = QuestionType.FreeText,
            Title = "What is the DfE number of the school the pupil went to? (optional)",
            QuestionHelpTitle = "How can I find a DfE number?",
            QuestionHelpText = "<p>Search for the school on <a href=\"https://get-information-schools.service.gov.uk\">Get information about schools</a>.</p>"
        };

        return new QuestionPartialModel
        {
            PageId = "dfe-number",
            Question = question,
            ResolvedTitle = question.Title
        };
    }

    private static async Task<string> RenderAsync(QuestionPartialModel model)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddCpdGovUkFrontend();
                });
                web.Configure(_ => { });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var routeData = new RouteData(new RouteValueDictionary { ["controller"] = "Journey" });
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.GetView(null, "~/Views/Journey/_Question.cshtml", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate the _Question view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var dictionary = new ViewDataDictionary<QuestionPartialModel>(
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
