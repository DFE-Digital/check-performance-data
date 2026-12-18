using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The confirm page names the page version that goes live, and its minor version, which each
// working-draft save changes. The editor approves those words, so a newer version, or new words in
// the same version, saved while the page was open is a different decision. The checks run again
// inside the transaction, so a save or a new follower that lands after the first checks is caught.
public sealed partial class PagePublishNotifierTests
{
    // A real version row, which the transaction locks. The page service is a fake that names it as
    // the version "publish draft" makes live.
    private async Task<Guid> AddTargetVersionAsync(int versionId, int minorVersion)
    {
        var rowId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageNodeVersions.Add(new PageNodeVersion
            {
                Id = rowId, PageNodeId = _pageId, VersionId = versionId, MinorVersion = minorVersion,
                Content = "{}", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        _pageNodes.GetPublishTargetAsync(_pageId).Returns(new PageNodeVersionDto
        {
            Id = rowId, VersionId = versionId, MinorVersion = minorVersion, Content = "{}"
        });
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(rowId);
        return rowId;
    }

    private async Task<PublishAndNotifyResult> PublishApprovingAsync(
        PagePublishNotifier sut, int count, int? version, int? minor)
    {
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);
        return (await sut.PublishAndNotifyAsync(_pageId,
            new PublishAndNotifyApproval(count, preview!.RuleKey, preview.TemplateVersionId, version,
                TargetMinorVersion: minor),
            "editor")).Result;
    }

    private async Task<bool> AnySendAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId);
    }

    [Fact]
    public async Task PublishAndNotify_WithTheApprovedPageVersion_Publishes()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await AddTargetVersionAsync(3, 1);
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 2, 3, 1);

        Assert.Equal(PublishAndNotifyResult.Published, result);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "editor");
        Assert.True(await AnySendAsync());
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(null, null)]
    [InlineData(4, 0)]
    [InlineData(4, null)]
    public async Task PublishAndNotify_WhenThePageVersionOrItsWordsChanged_PublishesNothing_AndQueuesNothing(
        int? approvedVersion, int? approvedMinor)
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await AddTargetVersionAsync(4, 1);
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 2, approvedVersion, approvedMinor);

        Assert.Equal(PublishAndNotifyResult.PageVersionChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await AnySendAsync());
    }

    // Another editor saves new words after the checks but before the transaction. The locked row
    // shows the new minor version, so nothing goes live and nobody is emailed.
    [Fact]
    public async Task PublishAndNotify_WhenTheWordsAreSavedAfterTheChecks_PublishesNothing_AndQueuesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        var rowId = await AddTargetVersionAsync(3, 1);
        await using (var other = fixture.CreateContext())
        {
            // The page service still reports minor version 1, as it did when the checks ran.
            await other.PageNodeVersions.Where(v => v.Id == rowId)
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.MinorVersion, 2));
        }
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 2, 3, 1);

        Assert.Equal(PublishAndNotifyResult.PageVersionChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await AnySendAsync());
    }

    // "Publish draft" resolves its target again. If that is not the approved row, the transaction
    // rolls back.
    [Fact]
    public async Task PublishAndNotify_WhenADifferentVersionWouldGoLive_RollsBack_AndQueuesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await AddTargetVersionAsync(3, 1);
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(Guid.NewGuid());
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 2, 3, 1);

        Assert.Equal(PublishAndNotifyResult.PageVersionChanged, result);
        Assert.False(await AnySendAsync());
    }

    // The audience grows after the first checks. The outbox reads it again inside the transaction,
    // and the number it writes must still agree with the one the editor approved.
    [Fact]
    public async Task PublishAndNotify_WhenTheAudienceGrowsAfterTheChecks_RollsBack_AndQueuesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        var rowId = await AddTargetVersionAsync(3, 1);
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(async _ =>
        {
            await AddWatchersAsync(60);
            return (Guid?)rowId;
        });
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 2, 3, 1);

        Assert.Equal(PublishAndNotifyResult.CountDrifted, result);
        Assert.False(await AnySendAsync());
    }

    // The audience goes over the ceiling after the first checks, within the drift allowance. The
    // editor did not confirm a send above the ceiling, so it is refused.
    [Fact]
    public async Task PublishAndNotify_WhenTheAudienceCrossesTheCeilingAfterTheChecks_RollsBack_AndQueuesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        var rowId = await AddTargetVersionAsync(3, 1);
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(async _ =>
        {
            await AddWatchersAsync(1);
            return (Guid?)rowId;
        });
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 2);
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx, settings), 2, 3, 1);

        Assert.Equal(PublishAndNotifyResult.RecipientCeilingExceeded, result);
        Assert.False(await AnySendAsync());
    }

    // Nobody follows the page. It goes live, nothing is queued, and the result says so rather than
    // reporting that people were told.
    [Fact]
    public async Task PublishAndNotify_WithNobodyToNotify_Publishes_AndSaysNobodyWasNotified()
    {
        await PublishTemplateAsync();
        await AddTargetVersionAsync(3, 1);
        await using var ctx = fixture.CreateContext();

        var result = await PublishApprovingAsync(Sut(ctx), 0, 3, 1);

        Assert.Equal(PublishAndNotifyResult.PublishedNobodyToNotify, result);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "editor");
        Assert.False(await AnySendAsync());
    }

    // GOV.UK Notify is not sending emails: the preview went only to the log, so it is not "sent".
    [Fact]
    public async Task SendMeACopy_WhenNotifyIsMocked_SaysSo()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "fake", Mocked = true });
        await using var ctx = fixture.CreateContext();

        Assert.Equal(PreviewCopyResult.Mocked, await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test"));
    }
}
