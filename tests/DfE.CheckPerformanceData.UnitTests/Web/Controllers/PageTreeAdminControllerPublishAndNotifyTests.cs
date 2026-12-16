using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

// The publish-and-notify confirm step: the editor's own preview banner.
public sealed partial class PageTreeAdminControllerTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string PublishAndNotifyViewSource() => File.ReadAllText(Path.Combine(
        Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..",
        "src", "DfE.CheckPerformanceData.Web", "Views", "PageTreeAdmin", "PublishAndNotify.cshtml"));

    [Theory]
    [InlineData(PreviewCopyResult.Sent)]
    [InlineData(PreviewCopyResult.Suppressed)]
    [InlineData(PreviewCopyResult.NotSent)]
    public async Task SendMeACopy_WritesTheEditorsOwnBannerKey_NotTheSubscriberBannerKey(PreviewCopyResult outcome)
    {
        // Public pages read the subscriber banner key. The editor's address must not wait there.
        var id = Guid.NewGuid();
        _currentUser.Email.Returns("editor@school.test");
        _publishNotifier.SendMeACopyAsync(id, "editor@school.test", Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(outcome);
        var sut = Sut();

        await sut.SendMeACopy(id, CancellationToken.None);

        Assert.False(sut.TempData.ContainsKey("NotificationBanner"));
        Assert.False(string.IsNullOrEmpty(sut.TempData[PageTreeAdminController.PreviewCopyBannerKey] as string));
    }

    [Fact]
    public void ThePublishAndNotifyView_ReadsThePreviewBannerKey_NotTheSubscriberBannerKey()
    {
        var src = PublishAndNotifyViewSource();

        Assert.DoesNotContain("\"NotificationBanner\"", src);
        Assert.Contains("TempData[PageTreeAdminController.PreviewCopyBannerKey]", src);
    }

    [Fact]
    public async Task PublishAndNotify_PassesTheApprovedPageVersionThrough()
    {
        var id = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PublishAndNotifyResult.Published);

        await Sut().PublishAndNotify(id, 5, "page-change", versionId, 7, 3, false, CancellationToken.None);

        await _publishNotifier.Received(1).PublishAndNotifyAsync(
            id, new PublishAndNotifyApproval(5, "page-change", versionId, 7, false, TargetMinorVersion: 3),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PublishAndNotify_PageVersionChanged_ReRendersWithTheFailure()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PublishAndNotifyResult.PageVersionChanged);
        _publishNotifier.PreviewAsync(id, Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyPreview
        {
            PageNodeId = id, PageTitle = "Page", PagePath = "page", TargetVersion = 4, WatcherCount = 5,
            RecipientCeiling = 5000
        });

        var result = await Sut().PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 3, null, false, CancellationToken.None);

        var vm = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(result).Model;
        Assert.Equal(PublishAndNotifyResult.PageVersionChanged,
            Assert.IsType<DfE.CheckPerformanceData.Web.Models.PageTree.PublishAndNotifyViewModel>(vm).Failure);
        await _service.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
    }

    [Fact]
    public async Task PublishDraftAndUnpublish_NeverCallTheCheckedPublishAndNotify()
    {
        var id = Guid.NewGuid();
        var sut = Sut();

        await sut.PublishDraft(id);
        await sut.Unpublish(id);

        await _publishNotifier.DidNotReceiveWithAnyArgs()
            .PublishAndNotifyAsync(default, default(PublishAndNotifyApproval)!, default);
    }

    [Fact]
    public void ThePublishAndNotifyView_PostsThePageVersionItShows()
    {
        var src = PublishAndNotifyViewSource();

        Assert.Contains("name=\"approvedTargetVersion\" value=\"@preview.TargetVersion\"", src);
    }

    [Fact]
    public async Task PublishAndNotify_Success_SaysFollowersAreToldNowOrInTheirSummary()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PublishAndNotifyResult.Published);
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.Equal(
            "Page published. 5 people follow this page. Each gets an email now or in their next summary email.",
            sut.TempData["PublishNotifyResult"]);
    }
}
