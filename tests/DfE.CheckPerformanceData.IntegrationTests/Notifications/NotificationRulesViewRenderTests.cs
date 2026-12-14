using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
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

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the email rules page through the real Razor view engine. The rule's status tag is markup
/// that no service test can see, and a rule that does not send must say so on the page an admin reads.
/// </summary>
public sealed class NotificationRulesViewRenderTests
{
    private static NotificationRuleView Rule(
        string name, bool enabled, NotificationRuleProblem problem, int? publishedVersion = 1) => new()
    {
        Id = Guid.NewGuid(), Key = $"key-{Guid.NewGuid():N}", Name = name, Trigger = "PagePublished",
        ScopePathPrefix = string.Empty, EmailTemplateKey = "page-changed", TemplateName = "Page changed",
        TemplatePublishedVersion = publishedVersion, Audience = "Watchers", IsEnabled = enabled,
        Problem = problem, ScopeHasPage = true, Sentence = $"Sentence for {name}"
    };

    [Fact]
    public async Task ARuleWhoseTemplateIsNotPublished_ShowsTheRedNotSendingTag_AndSaysWhy()
    {
        var html = await RenderAsync(Rule("Broken rule", enabled: true, NotificationRuleProblem.TemplateNotPublished, null));

        Assert.Contains("govuk-tag govuk-tag--red\">Not sending</strong>", html);
        Assert.Contains("template has no version in use, so this rule is skipped", html);
        Assert.DoesNotContain("govuk-tag--green", html);
    }

    [Fact]
    public async Task ADisabledRuleWithAProblem_StillShowsNotSending_NotOff()
    {
        var html = await RenderAsync(Rule("Broken and off", enabled: false, NotificationRuleProblem.TemplateMissing, null));

        Assert.Contains("Not sending</strong>", html);
        Assert.DoesNotContain("govuk-tag--grey", html);
    }

    [Fact]
    public async Task AWorkingRule_ShowsOn_AndNotNotSending()
    {
        var html = await RenderAsync(Rule("Good rule", enabled: true, NotificationRuleProblem.None));

        Assert.Contains("govuk-tag--green\">On</strong>", html);
        Assert.DoesNotContain("Not sending", html);
    }

    [Fact]
    public async Task AWorkingRuleThatIsTurnedOff_ShowsOff()
    {
        var html = await RenderAsync(Rule("Quiet rule", enabled: false, NotificationRuleProblem.None));

        Assert.Contains("govuk-tag--grey\">Off</strong>", html);
        Assert.DoesNotContain("Not sending", html);
    }

    private static async Task<string> RenderAsync(params NotificationRuleView[] rules)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddControllersWithViews()
                        .AddApplicationPart(typeof(PageController).Assembly);
                    services.AddGovUkFrontend(options => options.PrependErrorToTitle = false);
                });
                web.Configure(_ => { });
            })
            .StartAsync();

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var viewEngine = sp.GetRequiredService<ICompositeViewEngine>();
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var routeData = new RouteData();
        routeData.Values["controller"] = "NotificationRules";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, "Index", isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate Index view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var viewData = new ViewDataDictionary<NotificationRulesIndexViewModel>(
            new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = new NotificationRulesIndexViewModel { Rules = rules }
        };
        var tempData = new TempDataDictionary(httpContext, sp.GetRequiredService<ITempDataProvider>());

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, viewData, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);
        return writer.ToString();
    }
}
