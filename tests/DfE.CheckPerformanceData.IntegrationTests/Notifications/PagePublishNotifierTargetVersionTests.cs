using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The confirm page names the page version that goes live. The editor approves that version, so a
// newer version saved while the page was open is a different decision.
public sealed partial class PagePublishNotifierTests
{
    [Fact]
    public async Task PublishAndNotify_WithTheApprovedPageVersion_Publishes()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        _pageNodes.GetPublishTargetVersionAsync(_pageId).Returns(3);
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId,
            new PublishAndNotifyApproval(2, preview!.RuleKey, preview.TemplateVersionId, TargetVersion: 3),
            "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "editor");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public async Task PublishAndNotify_WhenThePageVersionChanged_PublishesNothing_AndQueuesNothing(int? approvedVersion)
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        _pageNodes.GetPublishTargetVersionAsync(_pageId).Returns(4);
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId,
            new PublishAndNotifyApproval(2, preview!.RuleKey, preview.TemplateVersionId, approvedVersion),
            "editor");

        Assert.Equal(PublishAndNotifyResult.PageVersionChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }
}
