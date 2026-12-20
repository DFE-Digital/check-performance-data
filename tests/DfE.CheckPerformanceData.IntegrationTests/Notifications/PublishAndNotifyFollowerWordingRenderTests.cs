using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.PageTree;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The figure on the confirm page counts the people who follow the page. Some of them get the
// change later, in a daily or weekly summary, so the page must not say they are all emailed now.
public sealed class PublishAndNotifyFollowerWordingRenderTests
{
    private const string ViewPath = "/Views/PageTreeAdmin/PublishAndNotify.cshtml";

    private static Task<string> RenderAsync(int watchers, int ceiling = 5000) =>
        MessagesInboxTests.RenderViewAsync(ViewPath, new PublishAndNotifyViewModel
        {
            YourEmail = "editor@example.test",
            Preview = new PublishAndNotifyPreview
            {
                PageNodeId = Guid.NewGuid(), PageTitle = "Exclusions guidance", PagePath = "guidance/exclusions",
                TargetVersion = 7, WatcherCount = watchers, Subject = "Exclusions guidance has changed",
                Body = "We updated it.", TemplateVersionId = Guid.NewGuid(), TemplateName = "Page changed",
                TemplateVersion = 4, RuleKey = "site-wide", RuleName = "Every page", RecipientCeiling = ceiling
            }
        });

    [Fact]
    public async Task TheFigure_IsLabelledAsFollowers_AndSaysSomeGetASummaryLater()
    {
        var html = await RenderAsync(3);

        Assert.DoesNotContain("People to email", html);
        Assert.Contains("People who follow this page", html);
        Assert.Contains("Some of them get this change later, in their daily or weekly summary email.", html);
    }

    [Fact]
    public async Task TheCeilingWarning_DoesNotSayEveryoneIsEmailedNow()
    {
        var html = await RenderAsync(6000, ceiling: 5000);

        Assert.DoesNotContain("This will email", html);
        Assert.Contains("6,000 people follow this page.", html);
    }
}
