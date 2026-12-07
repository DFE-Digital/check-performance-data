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

// Renders Views/Journey/_Checkbox.cshtml through the real Razor view engine, the same way
// FreeTextRenderTests does for the single-line input. The accessibility rules this pins are the
// ones docs/technical/frontend/accessibility.md records as defects found once: exactly one <h1> per page (the
// legend carries the heading, never a second one), and an aria-describedby that names only
// elements the view actually emits.
public sealed class CheckboxRenderTests
{
    private static Question YearsQuestion(string? hint = null, QuestionOption[]? options = null) => new()
    {
        Id = "years-to-remove",
        Type = QuestionType.Checkbox,
        Title = "Which years do you want to remove Billy B from?",
        Hint = hint,
            Options = options is not null ? options.ToList() :
        [
            new QuestionOption { Value = "2025-2026", Label = "2025 to 2026" },
            new QuestionOption { Value = "2024-2025", Label = "2024 to 2025" },
            new QuestionOption { Value = "2023-2024", Label = "2023 to 2024" }
        ]
    };

    [Fact]
    public async Task EveryVisibleOption_RendersACheckboxSharingTheQuestionsFormKey()
    {
        var html = await RenderAsync(YearsQuestion());

        Assert.Contains("type=\"checkbox\"", html);
        Assert.Equal(3, html.Split("type=\"checkbox\"").Length - 1);
        Assert.Equal(3, html.Split("name=\"q_years_to_remove\"").Length - 1);
        Assert.Contains("value=\"2024-2025\"", html);
        Assert.Contains("2024 to 2025", html);
    }

    [Fact]
    public async Task EveryCheckboxHasItsOwnLabelPointingAtItsOwnId()
    {
        var html = await RenderAsync(YearsQuestion());

        Assert.Contains("id=\"q_years_to_remove-2024-2025\"", html);
        Assert.Contains("for=\"q_years_to_remove-2024-2025\"", html);
    }

    [Fact]
    public async Task PreviouslyTickedBoxesComeBackChecked()
    {
        var html = await RenderAsync(YearsQuestion(),
            new QuestionAnswer { SelectedValues = ["2025-2026", "2023-2024"] });

        // Assert per input tag rather than on "value=... checked" adjacency: the input carries
        // an optional aria-describedby between the two whenever the option has its own hint.
        Assert.Contains("checked", InputTagFor(html, "q_years_to_remove-2025-2026"));
        Assert.Contains("checked", InputTagFor(html, "q_years_to_remove-2023-2024"));
        Assert.DoesNotContain("checked", InputTagFor(html, "q_years_to_remove-2024-2025"));
    }

    // The whole <input ...> tag carrying the given id.
    private static string InputTagFor(string html, string id)
    {
        var marker = $"id=\"{id}\"";
        var idAt = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(idAt >= 0, $"No element with {marker} was rendered.");
        var start = html.LastIndexOf("<input", idAt, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{marker} is not on an <input>.");
        return html[start..(html.IndexOf('>', idAt) + 1)];
    }

    // The page heading is the legend. A separate <h1> would give the page two.
    [Fact]
    public async Task AsThePageHeading_TheLegendCarriesTheOnlyH1()
    {
        var html = await RenderAsync(YearsQuestion(), isPageHeading: true);

        Assert.Equal(1, html.Split("<h1").Length - 1);
        Assert.Contains("govuk-fieldset__legend--l", html);
    }

    // The #969 subLabel rules on rendered checkbox output, mirroring RadioRenderTests: a
    // subLabel carrying markup renders only through the sanitised renderer (FR-008), and a
    // plain subLabel stays auto-encoded and renders unchanged (FR-004).
    [Fact]
    public async Task MarkupSubLabel_RendersSanitised_AndDropsEventHandlers()
    {
        var question = YearsQuestion(options: new[]
        {
            new QuestionOption
            {
                Value = "2025-2026",
                Label = "2025 to 2026",
                SubLabel = "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\" onerror=\"alert(1)\">Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)</a>"
            }
        });

        var html = await RenderAsync(question);

        Assert.Contains("id=\"q_years_to_remove-2025-2026-item-hint\"", html);
        Assert.Contains("aria-describedby=\"q_years_to_remove-2025-2026-item-hint\"", html);
        Assert.Contains("href=\"https://www.legislation.gov.uk/uksi/2024/208/made\"", html);
        Assert.Contains("class=\"govuk-link\"", html);
        Assert.Contains("Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)", html);
        Assert.DoesNotContain("onerror", html);
        Assert.DoesNotContain("alert", html);
    }

    [Fact]
    public async Task ScriptInSubLabel_IsStrippedFromTheRenderedPage()
    {
        var question = YearsQuestion(options: new[]
        {
            new QuestionOption
            {
                Value = "2024-2025",
                Label = "2024 to 2025",
                SubLabel = "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\">Ground I</a><script>location.href=\"https://evil.example\"</script>"
            }
        });

        var html = await RenderAsync(question);

        Assert.Contains("Ground I", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("evil.example", html);
    }

    [Fact]
    public async Task PlainSubLabel_RendersAutoEncodedAndUnwrapped()
    {
        var question = YearsQuestion(options: new[]
        {
            new QuestionOption
            {
                Value = "2023-2024",
                Label = "2023 to 2024",
                SubLabel = "The pupil is aged < 5"
            }
        });

        var html = await RenderAsync(question);

        Assert.Contains("The pupil is aged &lt; 5", html);
        // The Markdown path wraps plain text in a <p>; the auto-encoded path must not.
        Assert.DoesNotContain("<p", html);
    }

    // A dangling aria-describedby resolves to nothing and silently drops the whole description,
    // so the fieldset may only name ids the view emits.
    [Fact]
    public async Task WithNoHintAndNoError_TheFieldsetHasNoAriaDescribedby()
    {
        var html = await RenderAsync(YearsQuestion());

        Assert.DoesNotContain("aria-describedby", html);
    }

    [Fact]
    public async Task WithAHintAndAnError_TheFieldsetNamesBothRenderedIds()
    {
        var html = await RenderAsync(YearsQuestion(hint: "Select all that apply"), error: "Select a year");

        Assert.Contains("id=\"q_years_to_remove-hint\"", html);
        Assert.Contains("id=\"q_years_to_remove-error\"", html);
        Assert.Contains("aria-describedby=\"q_years_to_remove-hint q_years_to_remove-error\"", html);
    }

    private static async Task<string> RenderAsync(
        Question question, QuestionAnswer? existingAnswer = null,
        bool isPageHeading = false, string? error = null)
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
                    // The shared analytics filter partial @inject-s ISearchSurfaceFilter.
                    // Registering the all-surfaces default mirrors an unfiltered dashboard,
                    // which is the state these render assertions describe.
                    services.AddSingleton<
                        DfE.CheckPerformanceData.Application.Analytics.ISearchSurfaceFilter,
                        DfE.CheckPerformanceData.Application.Analytics.AllSearchSurfaces>();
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

        var view = viewEngine.FindView(actionContext, "_Checkbox", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate _Checkbox view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var model = new QuestionPartialModel
        {
            WindowId = Guid.NewGuid(),
            PageId = "years-to-remove",
            Question = question,
            ExistingAnswer = existingAnswer,
            IsPageHeading = isPageHeading,
            Error = error,
            ResolvedTitle = question.Title,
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
