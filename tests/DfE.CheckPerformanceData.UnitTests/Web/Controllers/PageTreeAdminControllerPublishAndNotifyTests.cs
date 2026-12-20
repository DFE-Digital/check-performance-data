using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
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

    // The send and the email log record the admin by sign-in id or address, as every other
    // notification action does, not by the display name, which can be empty under DfE Sign-in.
    [Fact]
    public async Task PublishAndNotify_NamesTheApproverBySignInId()
    {
        var id = Guid.NewGuid();
        _currentUser.UserId.Returns("sign-in-id-1");
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PublishAndNotifyResult.Published);

        await Sut().PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 7, 3, false, CancellationToken.None);

        await _publishNotifier.Received(1).PublishAndNotifyAsync(
            id, Arg.Is<PublishAndNotifyApproval>(a => a.ApprovedBy == "sign-in-id-1"),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("editor@school.test", "editor@school.test")]
    [InlineData(null, "sign-in-id-1")]
    public async Task SendMeACopy_NamesTheSenderByAddressOrSignInId(string? email, string expected)
    {
        var id = Guid.NewGuid();
        _currentUser.UserId.Returns("sign-in-id-1");
        _currentUser.Email.Returns(email);
        var sut = Sut();

        await sut.SendMeACopy(id, CancellationToken.None);

        await _publishNotifier.Received(1).SendMeACopyAsync(
            id, Arg.Any<string>(), expected, "sign-in-id-1", Arg.Any<CancellationToken>());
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
            id, Arg.Is<PublishAndNotifyApproval>(a => a.Count == 5 && a.RuleKey == "page-change"
                && a.TemplateVersionId == versionId && a.TargetVersion == 7 && !a.OverrideCeiling
                && a.TargetMinorVersion == 3),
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
            Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, 5));
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.Equal(
            "Page published. 5 people follow this page. Each gets an email now or in their next summary email.",
            sut.TempData["PublishNotifyResult"]);
    }

    [Fact]
    public async Task PublishAndNotify_Success_WhileSendingIsHeld_SaysTheEmailsWait()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, 5));
        _notifyRuntime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.SendingOff, KeySource: ValueSource.Admin, KeyName: "svc", KeyLast4: "AB12",
            TemplateId: "t", TemplateIdSource: ValueSource.Admin,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: false, ServiceLabel: "svc",
            ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Hold));
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.Equal(
            "Page published. 5 people follow this page. Email sending is turned off, so their emails "
            + "will wait until it is turned back on.",
            sut.TempData["PublishNotifyResult"]);
    }

    [Fact]
    public async Task PublishAndNotify_Success_WhileSimulating_SaysNobodyIsEmailed()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, 5));
        _notifyRuntime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.NoKey, KeySource: ValueSource.None, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "svc",
            ConfiguredValueWarnings: [], DirectSends: DirectSendBehaviour.Mock, Outbox: OutboxBehaviour.Simulate));
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.Equal(
            "Page published. 5 people follow this page. Emails are simulated on this site, so nobody is emailed.",
            sut.TempData["PublishNotifyResult"]);
    }

    [Fact]
    public async Task PublishAndNotify_Success_ReportsTheCountTheServiceQueued_NotTheCountPosted()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, 3));
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.StartsWith("Page published. 3 people follow this page.", (string)sut.TempData["PublishNotifyResult"]!);
    }

    [Fact]
    public async Task PublishAndNotify_Success_WithOneQueued_UsesTheSingularForm()
    {
        var id = Guid.NewGuid();
        _publishNotifier.PublishAndNotifyAsync(id, Arg.Any<PublishAndNotifyApproval>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, 1));
        var sut = Sut();

        await sut.PublishAndNotify(id, 5, "page-change", Guid.NewGuid(), 1, null, false, CancellationToken.None);

        Assert.StartsWith("Page published. 1 person follows this page.", (string)sut.TempData["PublishNotifyResult"]!);
    }

    [Fact]
    public async Task SendMeACopy_WhenTheRateLimitRefusedIt_SaysSo_NotThatItCouldNotBeSent()
    {
        var id = Guid.NewGuid();
        _currentUser.Email.Returns("editor@school.test");
        _publishNotifier.SendMeACopyAsync(id, "editor@school.test", Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PreviewCopyResult.RateLimited);
        var sut = Sut();

        await sut.SendMeACopy(id, CancellationToken.None);

        var banner = (string)sut.TempData[PageTreeAdminController.PreviewCopyBannerKey]!;
        Assert.Contains("allowance", banner);
        Assert.Contains("Try again later", banner);
        Assert.Contains("Nothing has been published", banner);
        Assert.DoesNotContain("could not be sent", banner);
    }

    [Fact]
    public async Task SendMeACopy_WhenItFailedForAnotherReason_StillSaysItCouldNotBeSent()
    {
        var id = Guid.NewGuid();
        _currentUser.Email.Returns("editor@school.test");
        _publishNotifier.SendMeACopyAsync(id, "editor@school.test", Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(PreviewCopyResult.NotSent);
        var sut = Sut();

        await sut.SendMeACopy(id, CancellationToken.None);

        Assert.Contains("could not be sent", (string)sut.TempData[PageTreeAdminController.PreviewCopyBannerKey]!);
    }
}
