using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Sending a test of an email template version, from its own page rather than forms embedded in the
// template editor — validation errors then re-render one small view model without rebuilding the
// editor's, and there are fewer merge collisions with the template admin area.
[RequireAdminSection(AdminNavKeys.NotificationTemplates)]
public sealed class EmailTemplateTestSendController(
    ITemplateTestSendService testSends,
    IAdminAccessPolicy adminAccess,
    ICurrentUserService currentUser,
    INotifyRuntime notifyRuntime) : Controller
{
    private const string BannerHeadingKey = "TestSendBannerHeading";
    private const string BannerBodyKey = "TestSendBannerBody";
    private const string BannerIsSuccessKey = "TestSendBannerIsSuccess";

    [HttpGet("/admin/notifications/templates/{id:guid}/versions/{version:int}/test")]
    public async Task<IActionResult> Index(Guid id, int version, CancellationToken cancellationToken)
    {
        var context = await testSends.GetContextAsync(id, version, cancellationToken);
        if (context is null) return NotFound();

        return View(await BuildViewModelAsync(context, cancellationToken));
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/test/me")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendToMe(Guid id, int version, CancellationToken cancellationToken)
    {
        var result = await testSends.SendToSelfAsync(id, version, CurrentSender(), cancellationToken);
        return await AfterSendAsync(id, version, result, address: null, cancellationToken);
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/test/address")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplateTestSend)]
    public async Task<IActionResult> SendToAddress(Guid id, int version, string? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            var context = await testSends.GetContextAsync(id, version, cancellationToken);
            if (context is null) return NotFound();

            var blank = TemplateTestSendMessages.EnterAnAddress("test-address");
            return View("Index", await BuildViewModelAsync(context, cancellationToken, address, blank.Message));
        }

        var result = await testSends.SendToAddressAsync(id, version, CurrentSender(), address, cancellationToken);
        return await AfterSendAsync(id, version, result, address, cancellationToken);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private TemplateTestSender CurrentSender() =>
        new(currentUser.UserId, currentUser.DisplayName, currentUser.Email);

    private async Task<IActionResult> AfterSendAsync(
        Guid id, int version, TemplateTestSendResult result, string? address, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case TemplateTestSendStatus.Sent:
                TempData[BannerHeadingKey] = "Success";
                TempData[BannerBodyKey] = $"Test email sent to {result.MaskedRecipient}.";
                TempData[BannerIsSuccessKey] = true;
                return RedirectToAction(nameof(Index), new { id, version });

            case TemplateTestSendStatus.Logged:
                TempData[BannerHeadingKey] = "Test email logged, not sent";
                TempData[BannerBodyKey] =
                    $"Written to the application log for {result.MaskedRecipient}. This environment " +
                    "uses the console fake, so nothing was actually sent.";
                TempData[BannerIsSuccessKey] = false;
                return RedirectToAction(nameof(Index), new { id, version });

            case TemplateTestSendStatus.NoSuchVersion:
                return NotFound();
        }

        // Every other status re-renders the page with an error — no banner, the typed address kept
        // so it is not lost, and never anything written to TempData that could carry it across a
        // redirect (there is no redirect on this path, so nothing to keep). A "send to me" failure
        // (address is null) has no field to attach an inline error to, so it goes on SelfError
        // instead of AddressError — dropping it silently here would mean the only limit an
        // administrator can hit with no typed input ever explains itself.
        var context = await testSends.GetContextAsync(id, version, cancellationToken);
        if (context is null) return NotFound();

        var message = TemplateTestSendMessages.For(result, "test-address");
        var addressError = address is not null ? message?.Message : null;
        var selfError = address is null ? message?.Message : null;

        return View("Index", await BuildViewModelAsync(context, cancellationToken, address, addressError, selfError));
    }

    private async Task<TemplateTestSendViewModel> BuildViewModelAsync(
        TemplateTestSendContext context, CancellationToken cancellationToken,
        string? address = null, string? addressError = null, string? selfError = null)
    {
        var canSendToAddress = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationTemplateTestSend);
        var recent = await testSends.RecentAsync(context.TemplateId, cancellationToken: cancellationToken);
        var notifyState = await notifyRuntime.GetStateAsync(cancellationToken);

        return new TemplateTestSendViewModel
        {
            TemplateId = context.TemplateId,
            TemplateName = context.TemplateName,
            VersionNumber = context.VersionNumber,
            IsPublished = context.IsPublished,
            PreviewSubject = context.PreviewSubject,
            YourEmail = string.IsNullOrWhiteSpace(currentUser.Email) ? null : currentUser.Email,
            CanSendToAddress = canSendToAddress,
            IsFakeNotify = !notifyState.IsLive,
            MarkdownWarnings = context.MarkdownWarnings,
            Recent = recent,
            Address = address,
            AddressError = addressError,
            SelfError = selfError,
            BannerHeading = TempData[BannerHeadingKey] as string,
            BannerBody = TempData[BannerBodyKey] as string,
            BannerIsSuccess = TempData[BannerIsSuccessKey] is true
        };
    }
}
