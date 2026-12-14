using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.PageTree;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The publish and notify confirmation page, through the real Razor view engine.
public sealed class PublishAndNotifyViewRenderTests
{
    private const string ViewPath = "/Views/PageTreeAdmin/PublishAndNotify.cshtml";

    private static PublishAndNotifyPreview Preview(int watchers = 3) => new()
    {
        PageNodeId = Guid.NewGuid(), PageTitle = "Exclusions guidance", PagePath = "guidance/exclusions",
        TargetVersion = 7, WatcherCount = watchers, Subject = "Exclusions guidance has changed",
        Body = "We updated it.", TemplateVersionId = Guid.NewGuid(), TemplateName = "Page changed",
        TemplateVersion = 4, RuleKey = "site-wide", RuleName = "Every page", RecipientCeiling = 5000
    };

    private static Task<string> RenderAsync(PublishAndNotifyPreview preview, PublishAndNotifyResult? failure = null) =>
        MessagesInboxTests.RenderViewAsync(ViewPath, new PublishAndNotifyViewModel
        {
            Preview = preview, YourEmail = "editor@example.test", Failure = failure
        });

    [Fact]
    public async Task TheConfirmPage_ShowsTitle_Path_TargetVersion_TemplateNameAndVersion()
    {
        var html = await RenderAsync(Preview());

        Assert.Contains("Exclusions guidance", html);
        Assert.Contains("/guidance/exclusions", html);
        Assert.Contains("Version 7", html);
        Assert.Contains("Page changed (version 4)", html);
    }

    [Fact]
    public async Task TheConfirmPage_SaysAScheduledPublishNeverSendsEmails()
    {
        var html = await RenderAsync(Preview());

        Assert.Contains("A scheduled publish never sends emails.", html);
    }

    [Fact]
    public async Task WhenTheCountDrifted_ShowsAnErrorSummary_LinkingToTheCount()
    {
        var html = await RenderAsync(Preview(1234), PublishAndNotifyResult.CountDrifted);

        Assert.Contains("govuk-error-summary", html);
        Assert.Contains("Nothing has been published", html);
        Assert.Matches("<a class=\"govuk-link\" href=\"#watcher-count\">", html);
        Assert.Matches("id=\"watcher-count\"", html);
    }

    [Fact]
    public async Task TheWatcherCount_UsesThousandsSeparators()
    {
        var html = await RenderAsync(Preview(1234));

        Assert.Contains("<strong id=\"watcher-count\">1,234</strong>", html);
        Assert.Contains("Publish and notify 1,234", html.Replace("\r", "").Replace("\n", " ").Replace("  ", " "));
    }
}
