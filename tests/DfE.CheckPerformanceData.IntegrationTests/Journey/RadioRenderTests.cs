using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Controllers.Journey;
using GovUk.Frontend.AspNetCore;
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

// Renders Views/Journey/_Radio.cshtml through the real Razor view engine, the way
// CheckboxRenderTests does for _Checkbox.cshtml. Pins the #969 subLabel rules on rendered
// output: a subLabel carrying markup renders only through the sanitised renderer (FR-008),
// so hostile attributes never reach the page, and a plain subLabel stays auto-encoded and
// renders unchanged (FR-004).
public sealed class RadioRenderTests
{
    // The KS2 / KS4 June remove journey question the change targets, with option subLabels.
    private static Question WhyRemovedQuestion(params QuestionOption[] options) => new()
    {
        Id = "why-removed",
        Type = QuestionType.Radio,
        Title = "Why has Nina Smith been removed from your school roll?",
        Hint = "Select one option",
        Options = options.ToList()
    };

    // FR-008: the rendered hint passes through the sanitised path. The event handler the
    // markup carries is dropped and the GOV.UK link keeps its class and href.
    [Fact]
    public async Task MarkupSubLabel_RendersSanitised_AndDropsEventHandlers()
    {
        var html = await RenderAsync(WhyRemovedQuestion(
            new QuestionOption
            {
                Value = "not-returned-after-agreed-leave",
                Label = "Not come back after an agreed period of leave",
                SubLabel = "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\" onerror=\"alert(1)\">Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)</a>"
            }));

        Assert.Contains("id=\"q_why_removed-not-returned-after-agreed-leave-item-hint\"", html);
        // The described-by association is kept, so the hint's words are read with the option.
        // A screen reader reads the link's label out of the association; the link itself is
        // announced by its own text, not by the described-by relationship.
        Assert.Contains("aria-describedby=\"q_why_removed-not-returned-after-agreed-leave-item-hint\"", html);
        Assert.Contains("href=\"https://www.legislation.gov.uk/uksi/2024/208/made\"", html);
        Assert.Contains("class=\"govuk-link\"", html);
        Assert.Contains("Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)", html);
        Assert.DoesNotContain("onerror", html);
        Assert.DoesNotContain("alert", html);
    }

    [Fact]
    public async Task ScriptInSubLabel_IsStrippedFromTheRenderedPage()
    {
        var html = await RenderAsync(WhyRemovedQuestion(
            new QuestionOption
            {
                Value = "no-agreed-leave-or-reason",
                Label = "Been absent for a long time with no agreed leave and no clear reason",
                SubLabel = "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\">Ground I</a><script>location.href=\"https://evil.example\"</script>"
            }));

        Assert.Contains("Ground I", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("evil.example", html);
    }

    // FR-004: a hint that carries no markup renders unchanged: the plain path stays
    // auto-encoded, and nothing the flow author wrote is interpreted as a tag.
    [Fact]
    public async Task PlainSubLabel_RendersAutoEncoded()
    {
        var html = await RenderAsync(WhyRemovedQuestion(
            new QuestionOption
            {
                Value = "other",
                Label = "Other",
                SubLabel = "Tell us the code, for example 9(1)(h) & 9(1)(i)"
            }));

        Assert.Contains("Tell us the code, for example 9(1)(h) &amp; 9(1)(i)", html);
        // No error on the model, so the partial renders no error message markup at all.
        Assert.DoesNotContain("<span", html);
    }

    // FR-004, the edge that separated Contains('<') from the renderer's tag test: a lone
    // "<" with no tag after it is not markup. ContainsMarkup must not route it through the
    // sanitiser, or the value would gain a Markdown <p> wrapper instead of rendering as typed.
    [Fact]
    public async Task PlainSubLabel_WithALoneLessThan_RendersAutoEncodedAndUnwrapped()
    {
        var html = await RenderAsync(WhyRemovedQuestion(
            new QuestionOption
            {
                Value = "under-age",
                Label = "Under age",
                SubLabel = "The pupil is aged < 5"
            }));

        Assert.Contains("The pupil is aged &lt; 5", html);
        // The Markdown path wraps plain text in a <p>; the auto-encoded path must not.
        Assert.DoesNotContain("<p", html);
    }

    // The host mirrors CheckboxRenderTests.RenderAsync. The partial renders through the real
    // Razor view engine, so the output here is what the browser receives for the option hint.
    private static async Task<string> RenderAsync(Question question)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddGovUkFrontend();
                    // _OptionSubLabel.cshtml @inject-s the renderer for the sanitised subLabel path.
                    services.AddScoped<IHtmlRenderingService, HtmlRenderingService>();
                });
                web.Configure(_ => { });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();

        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var routeData = new RouteData();
        routeData.Values["controller"] = "Journey";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, "_Radio", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate _Radio view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var model = new QuestionPartialModel
        {
            WindowId = Guid.NewGuid(),
            PageId = "child-missing-education",
            Question = question,
            ResolvedTitle = "Why has Nina Smith been removed from your school roll?",
            VisibleOptions = question.Options ?? []
        };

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
