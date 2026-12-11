using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;
using DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;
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
    [RequiresNoStore]
    public async Task<IActionResult> Index(Guid id, int version, CancellationToken cancellationToken)
    {
        // The page shows recipient addresses from earlier test sends, so it must not stay in a shared cache.
        Response.NoStore();

        var context = await testSends.GetContextAsync(id, version, cancellationToken);
        if (context is null) return NotFound();

        return View(await BuildViewModelAsync(context, cancellationToken));
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/test/me")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> SendToMe(Guid id, int version, CancellationToken cancellationToken)
    {
        // A re-render shows the sender's own address, so it must not stay in a shared cache.
        Response.NoStore();

        var result = await testSends.SendToSelfAsync(id, version, CurrentSender(), cancellationToken);
        return await AfterSendAsync(id, version, result, address: null, cancellationToken);
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/test/addresses")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplateTestSend)]
    [RequiresNoStore]
    public async Task<IActionResult> SendToAddresses(Guid id, int version, string? addresses, CancellationToken cancellationToken)
    {
        // The re-render lists the typed recipient addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var batch = await testSends.SendToAddressesAsync(id, version, CurrentSender(), addresses, cancellationToken);

        if (batch.Status == TemplateTestSendStatus.NoSuchVersion) return NotFound();

        if (batch.Status == TemplateTestSendStatus.InvalidAddress || batch.Status == TemplateTestSendStatus.LinkRejected)
        {
            var context = await testSends.GetContextAsync(id, version, cancellationToken);
            if (context is null) return NotFound();

            return View("Index", await BuildViewModelAsync(
                context, cancellationToken, addresses, batch.AddressListError));
        }

        // batch.Status == Sent: the batch ran — Results holds one row per address. Rendered inline
        // rather than via TempData + redirect, because a results table is too much to carry across
        // a redirect and the admin test-email form uses the same non-redirecting convention.
        var sentContext = await testSends.GetContextAsync(id, version, cancellationToken);
        if (sentContext is null) return NotFound();

        return View("Index", await BuildViewModelAsync(
            sentContext, cancellationToken, addressesResults: batch.Results));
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
        string? addresses = null, string? addressesError = null, string? selfError = null,
        IReadOnlyList<TemplateTestRecipientResult>? addressesResults = null)
    {
        var canSendToAddress = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationTemplateTestSend);
        var recent = await testSends.RecentAsync(context.TemplateId, cancellationToken: cancellationToken);
        var notifyState = await notifyRuntime.GetStateAsync(cancellationToken);

        var rows = addressesResults?.Select(r => new NotifyTestEmailRow
        {
            MaskedAddress = r.MaskedRecipient,
            Result = ResultText(r)
        }).ToList() ?? [];

        string? addressesBannerHeading = null;
        string? addressesBannerBody = null;
        var addressesBannerIsSuccess = false;
        if (addressesResults is { Count: > 0 })
        {
            var total = addressesResults.Count;
            var sentCount = addressesResults.Count(r => r.Status == TemplateTestSendStatus.Sent);
            var loggedCount = addressesResults.Count(r => r.Status == TemplateTestSendStatus.Logged);

            if (sentCount == total)
            {
                addressesBannerHeading = "Test email sent";
                addressesBannerBody = $"Sent to {total} address{(total == 1 ? "" : "es")}.";
                addressesBannerIsSuccess = true;
            }
            else if (loggedCount == total)
            {
                var reason = addressesResults[0].MockReason ?? NotifyMockReason.NoKey;
                addressesBannerHeading = "Test email logged, not sent";
                addressesBannerBody = $"{NotifyMockReasonSentence.For(reason)} The email was written to the application log instead.";
            }
            else
            {
                addressesBannerHeading = $"Test email sent to {sentCount} of {total} addresses";
            }
        }

        return new TemplateTestSendViewModel
        {
            TemplateId = context.TemplateId,
            TemplateName = context.TemplateName,
            VersionNumber = context.VersionNumber,
            IsLive = context.IsLive,
            PreviewSubject = context.PreviewSubject,
            YourEmail = string.IsNullOrWhiteSpace(currentUser.Email) ? null : currentUser.Email,
            CanSendToAddress = canSendToAddress,
            IsFakeNotify = !notifyState.IsLive,
            MarkdownWarnings = context.MarkdownWarnings,
            Recent = recent,
            Addresses = addresses,
            AddressesError = addressesError,
            SelfError = selfError,
            AddressesResults = rows,
            AddressesBannerHeading = addressesBannerHeading,
            AddressesBannerBody = addressesBannerBody,
            AddressesBannerIsSuccess = addressesBannerIsSuccess,
            BannerHeading = TempData[BannerHeadingKey] as string,
            BannerBody = TempData[BannerBodyKey] as string,
            BannerIsSuccess = TempData[BannerIsSuccessKey] is true
        };
    }

    private static string ResultText(TemplateTestRecipientResult result) =>
        result.Status switch
        {
            TemplateTestSendStatus.Sent => "Sent",
            TemplateTestSendStatus.Logged => "Logged, not sent",
            TemplateTestSendStatus.NotOnGuestList => "Not sent: this address is not on the team or guest list",
            TemplateTestSendStatus.Suppressed => "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it",
            TemplateTestSendStatus.RateLimited => TestSendRateLimitSentence.For(result.Limit!.Value, result.LimitValue!.Value),
            _ => "Not sent: GOV.UK Notify rejected it"
        };
}
