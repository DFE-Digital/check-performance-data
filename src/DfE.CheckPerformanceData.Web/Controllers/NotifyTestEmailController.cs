using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The admin test-email form: a plain email to up to TestSendMaxRecipients addresses the caller
// chose, the nearest thing in the codebase to a mail relay — which is why it carries its own
// grant on top of the settings-area class gate rather than riding along with the key/ids/sending
// actions. Validation, rate limiting and the sequential, early-stopping batch behaviour all live in
// ITestEmailService.SendToAddressesAsync, which shares its limits with the multi-address template
// test send so the two forms cannot double their allowance between them.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class NotifyTestEmailController(
    ITestEmailService testEmailService,
    ICurrentUserService currentUser,
    IOptions<NotificationAbuseSettings> abuseOptions,
    ILogger<NotifyTestEmailController> logger) : Controller
{
    private const string ResultKey = "TestEmailResult";

    [HttpGet("/admin/notifications/settings/test-email")]
    [RequireAdminSection(AdminNavKeys.NotificationTestEmail)]
    [RequiresNoStore]
    public IActionResult Index()
    {
        // The page echoes the addresses typed in, so it must not stay in a shared cache.
        Response.NoStore();

        var result = TestSendResultSummary.TakeFrom(TempData, ResultKey);
        return View(new NotifyTestEmailViewModel
        {
            MaxRecipients = abuseOptions.Value.TestSendMaxRecipients,
            BannerHeading = result?.Heading,
            BannerBody = result?.Body,
            BannerIsSuccess = result?.IsSuccess ?? false,
            Results = result?.Rows ?? []
        });
    }

    [HttpPost("/admin/notifications/settings/test-email")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTestEmail)]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? to, string? subject, string? body, CancellationToken cancellationToken)
    {
        // The page echoes the addresses typed in, so it must not stay in a shared cache.
        Response.NoStore();

        var maxRecipients = abuseOptions.Value.TestSendMaxRecipients;
        var sender = new TemplateTestSender(currentUser.UserId, currentUser.DisplayName, currentUser.Email);

        var batch = await testEmailService.SendToAddressesAsync(to, subject, body, sender, cancellationToken);

        if (!batch.IsValid)
        {
            return View(new NotifyTestEmailViewModel
            {
                MaxRecipients = maxRecipients,
                To = to, Subject = subject, Body = body,
                ToError = batch.ToError, SubjectError = batch.SubjectError, BodyError = batch.BodyError
            });
        }

        var outcomes = batch.Outcomes;

        var rows = outcomes.Select(BuildRow).ToList();
        var total = outcomes.Count;
        var sentCount = outcomes.Count(o => o.WasAttempted && o.Result!.Status == TestEmailStatus.Sent);
        var loggedCount = outcomes.Count(o => o.WasAttempted && o.Result!.Status == TestEmailStatus.Logged);

        string bannerHeading;
        string? bannerBody = null;
        var bannerIsSuccess = false;

        if (sentCount == total)
        {
            bannerHeading = "Test email sent";
            bannerBody = $"Sent to {total} address{(total == 1 ? "" : "es")}.";
            bannerIsSuccess = true;
        }
        else if (loggedCount == total)
        {
            var reason = outcomes[0].Result!.MockReason ?? NotifyMockReason.NoKey;
            bannerHeading = "Test email logged, not sent";
            bannerBody = $"{NotifyMockReasonSentence.For(reason)} The email was written to the application log instead.";
        }
        else
        {
            bannerHeading = $"Test email sent to {sentCount} of {total} addresses";
        }

        logger.LogInformation(
            "Admin test email: {Sent} sent, {Logged} logged, {Total} total, by {UserId}",
            sentCount, loggedCount, total, sender.UserId);

        // Post, redirect, get: a refresh or a double submit of the page must not send again. The
        // rows hold masked addresses only.
        new TestSendResultSummary(bannerHeading, bannerBody, bannerIsSuccess, rows).SaveTo(TempData, ResultKey);
        return new SeeOtherRedirectResult("/admin/notifications/settings/test-email");
    }

    private static NotifyTestEmailRow BuildRow(TestSendBatchOutcome<TestEmailSendResult> outcome)
    {
        var masked = outcome.WasAttempted ? outcome.Result!.MaskedRecipient! : RecipientMask.Mask(outcome.Address);

        var result = outcome.WasAttempted
            ? outcome.Result!.Status switch
            {
                TestEmailStatus.Sent => "Sent",
                TestEmailStatus.Logged => "Logged, not sent",
                TestEmailStatus.NotOnGuestList => "Not sent: this address is not on the team or guest list",
                TestEmailStatus.Suppressed => "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it",
                _ => "Not sent: GOV.UK Notify rejected it"
            }
            : TestSendRateLimitSentence.For(outcome.Refusal!);

        return new NotifyTestEmailRow { MaskedAddress = masked, Result = result };
    }
}
