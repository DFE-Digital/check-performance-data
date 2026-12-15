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
}
