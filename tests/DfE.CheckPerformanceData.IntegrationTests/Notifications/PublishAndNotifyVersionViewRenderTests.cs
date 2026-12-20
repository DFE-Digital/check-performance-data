using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.PageTree;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The publish and notify confirmation page carries the page version it names, and says so when
// that version changed before the editor confirmed.
public sealed class PublishAndNotifyVersionViewRenderTests
{
    private const string ViewPath = "/Views/PageTreeAdmin/PublishAndNotify.cshtml";

    private static PublishAndNotifyPreview Preview() => new()
    {
        PageNodeId = Guid.NewGuid(), PageTitle = "Exclusions guidance", PagePath = "guidance/exclusions",
        TargetVersion = 7, WatcherCount = 3, Subject = "Exclusions guidance has changed",
        Body = "We updated it.", TemplateVersionId = Guid.NewGuid(), TemplateName = "Page changed",
        TemplateVersion = 4, RuleKey = "site-wide", RuleName = "Every page", RecipientCeiling = 5000
    };

    private static Task<string> RenderAsync(PublishAndNotifyResult? failure = null) =>
        MessagesInboxTests.RenderViewAsync(ViewPath, new PublishAndNotifyViewModel
        {
            Preview = Preview(), YourEmail = "editor@example.test", Failure = failure
        });

    [Fact]
    public async Task TheConfirmForm_PostsThePageVersionItNames()
    {
        var html = await RenderAsync();

        Assert.Contains("<input type=\"hidden\" name=\"approvedTargetVersion\" value=\"7\" />", html);
    }

    [Fact]
    public async Task WhenThePageVersionChanged_ShowsAnErrorSummary_LinkingToTheVersion()
    {
        var html = await RenderAsync(PublishAndNotifyResult.PageVersionChanged);

        Assert.Contains("govuk-error-summary", html);
        Assert.Contains("Nothing has been published", html);
        Assert.Contains("<a class=\"govuk-link\" href=\"#target-version\">The version of the page to publish has changed</a>", html);
        Assert.Contains("id=\"target-version\"", html);
    }
}
