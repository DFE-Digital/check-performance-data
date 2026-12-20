using DfE.CheckPerformanceData.Web.Startup;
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

    [Fact]
    public async Task Index_ListJoinedRule_ShowsItsSentence()
    {
        var rule = Rule("Welcome rule", enabled: true, NotificationRuleProblem.None) with
        {
            Trigger = "ListJoined", Sentence = "When someone joins the News mailing list, email that person once using the List welcome template."
        };

        var html = await RenderAsync(rule);

        Assert.Contains("When someone joins the News mailing list, email that person once using the List welcome template.", html);
    }

    [Fact]
    public async Task Index_SeededListWelcome_ShowsDisabled()
    {
        var rule = Rule("List welcome", enabled: false, NotificationRuleProblem.None) with { Trigger = "ListJoined" };

        var html = await RenderAsync(rule);

        Assert.Contains("govuk-tag--grey\">Off</strong>", html);
    }

    [Fact]
    public async Task Index_ListJoinedRuleWithAPageTemplate_SaysTheTemplateIsForAnotherTrigger_InTheRulesOwnWords()
    {
        var rule = Rule("Welcome rule", enabled: true, NotificationRuleProblem.TemplateForAnotherTrigger) with { Trigger = "ListJoined" };

        var html = await RenderAsync(rule);

        Assert.DoesNotContain("not used for page publications", html);
        Assert.Contains("not used for this kind of rule", html);
    }

    [Fact]
    public async Task CreateForm_HasATriggerRadioGroup_WithLabels()
    {
        var html = await RenderFormAsync(new NotificationRuleFormModel { Trigger = "PagePublished", IsEnabled = true });

        Assert.Contains("When should this rule send?", html);
        Assert.Matches("<input[^>]*name=\"Trigger\"[^>]*type=\"radio\"[^>]*value=\"PagePublished\"", html);
        Assert.Matches("<input[^>]*name=\"Trigger\"[^>]*type=\"radio\"[^>]*value=\"ListJoined\"", html);
        Assert.Matches("<label[^>]*for=\"Trigger-PagePublished\"[^>]*>\\s*Page published", html);
        Assert.Matches("<label[^>]*for=\"Trigger-ListJoined\"[^>]*>\\s*Someone joins a mailing list", html);
    }

    [Fact]
    public async Task CreateForm_ListSelect_HasALabel()
    {
        var html = await RenderFormAsync(new NotificationRuleFormModel
        {
            Trigger = "ListJoined",
            ListOptions = [new("Any mailing list", ""), new("News", "news")]
        });

        Assert.Matches("<label[^>]*for=\"ScopeListKey\"[^>]*>\\s*Which mailing list", html);
        Assert.Matches("<select[^>]*id=\"ScopeListKey\"[^>]*name=\"ScopeListKey\"", html);
        Assert.Contains(">Any mailing list</option>", html);
        Assert.Contains(">News</option>", html);
    }

    [Fact]
    public async Task EditForm_ShowsTheTriggerAsText_WithNoRadios()
    {
        var html = await RenderFormAsync(new NotificationRuleFormModel
        {
            Id = Guid.NewGuid(), Trigger = "ListJoined", ScopeListKey = "news",
            ListOptions = [new("Any mailing list", ""), new("News", "news")]
        });

        Assert.DoesNotContain("type=\"radio\"", html);
        Assert.Contains("Someone joins a mailing list", html);
        Assert.Contains("<input type=\"hidden\" name=\"Trigger\" value=\"ListJoined\"", html);
    }

    private static async Task<string> RenderFormAsync(NotificationRuleFormModel model) =>
        await RenderViewAsync("Edit", model);

    private static async Task<string> RenderAsync(params NotificationRuleView[] rules) =>
        await RenderViewAsync("Index", new NotificationRulesIndexViewModel
        {
            Rules = new AdminListPage<NotificationRuleView>(rules, rules.Length, 1, 20)
        });

    // Turn on or off, and delete, post the rule's version so a change made meanwhile is refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Index_TurnOnOffAndDeleteForms_PostTheRuleVersion(bool enabled)
    {
        var html = await RenderAsync(Rule("Version rule", enabled, NotificationRuleProblem.None) with { Version = 23 });

        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(
            html, "<input type=\"hidden\" name=\"version\" value=\"23\" />").Count);
    }

    [Fact]
    public async Task Edit_PostsTheRuleVersion()
    {
        var html = await RenderFormAsync(new NotificationRuleFormModel { Name = "X", Version = 23 });

        Assert.Contains("<input type=\"hidden\" name=\"Version\" value=\"23\" />", html);
    }

    [Fact]
    public async Task Index_WithMoreThanOnePage_ShowsAPager()
    {
        var html = await RenderViewAsync("Index", new NotificationRulesIndexViewModel
        {
            Rules = new AdminListPage<NotificationRuleView>(
                [Rule("Good rule", enabled: true, NotificationRuleProblem.None)], Total: 25, Page: 2, PageSize: 20)
        });

        Assert.Contains("govuk-pagination", html);
        Assert.Contains("href=\"/admin/notifications/rules?page=1\" rel=\"prev\"", html);
        Assert.DoesNotContain("rel=\"next\"", html);
    }

    private static async Task<string> RenderViewAsync<TModel>(string viewName, TModel model)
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
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var routeData = new RouteData();
        routeData.Values["controller"] = "NotificationRules";
        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());

        var view = viewEngine.FindView(actionContext, viewName, isMainPage: false);
        Assert.True(view.Success,
            $"Could not locate {viewName} view. Searched: {string.Join(", ", view.SearchedLocations ?? [])}");

        var viewData = new ViewDataDictionary<TModel>(
            new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };
        var tempData = new TempDataDictionary(httpContext, sp.GetRequiredService<ITempDataProvider>());

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            actionContext, view.View, viewData, tempData, writer, new HtmlHelperOptions());
        await view.View.RenderAsync(viewContext);
        return writer.ToString();
    }
}
