using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The admin test-email form: a plain email to up to TestSendMaxRecipients addresses the caller
// chose, the nearest thing in the codebase to a mail relay — which is why it carries its own
// grant on top of the settings-area class gate rather than riding along with the key/ids/sending
// actions. Rate limiting and the sequential, early-stopping batch behaviour are TestSendBatchRunner,
// shared with the multi-address template test send so the two forms cannot double their allowance
// between them.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class NotifyTestEmailController(
    ITestEmailService testEmailService,
    TestSendBatchRunner batchRunner,
    ICurrentUserService currentUser,
    IOptions<NotificationAbuseSettings> abuseOptions,
    ILogger<NotifyTestEmailController> logger) : Controller
{
    [HttpGet("/admin/notifications/settings/test-email")]
    [RequireAdminSection(AdminNavKeys.NotificationTestEmail)]
    public IActionResult Index() =>
        View(new NotifyTestEmailViewModel { MaxRecipients = abuseOptions.Value.TestSendMaxRecipients });

    [HttpPost("/admin/notifications/settings/test-email")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTestEmail)]
    public async Task<IActionResult> Index(string? to, string? subject, string? body, CancellationToken cancellationToken)
    {
        var abuse = abuseOptions.Value;
        var recipients = RecipientList.Parse(to, abuse.TestSendMaxRecipients);

        string? toError = null;
        if (recipients.IsEmpty)
        {
            toError = "Enter at least one email address";
        }
        else if (recipients.TooMany)
        {
            toError = $"Enter no more than {abuse.TestSendMaxRecipients} email addresses";
        }
        else if (recipients.Invalid.Count > 0)
        {
            toError = "Enter email addresses in the correct format, like name@example.com. Check: " +
                string.Join(", ", recipients.Invalid);
        }

        string? subjectError = null;
        if (string.IsNullOrWhiteSpace(subject))
        {
            subjectError = "Enter a subject";
        }
        else if (subject.Length > 200)
        {
            subjectError = "Subject must be 200 characters or fewer";
        }

        string? bodyError = null;
        if (string.IsNullOrWhiteSpace(body))
        {
            bodyError = "Enter a body";
        }
        else if (body.Length > 5000)
        {
            bodyError = "Body must be 5,000 characters or fewer";
        }

        if (toError is not null || subjectError is not null || bodyError is not null)
        {
            return View(new NotifyTestEmailViewModel
            {
                MaxRecipients = abuse.TestSendMaxRecipients,
                To = to, Subject = subject, Body = body,
                ToError = toError, SubjectError = subjectError, BodyError = bodyError
            });
        }

        var sender = new TemplateTestSender(currentUser.UserId, currentUser.DisplayName, currentUser.Email);

        var outcomes = await batchRunner.RunAsync(
            recipients.Addresses,
            sender.UserId,
            (address, ct) => testEmailService.SendAsync(new TestEmailRequest(address, subject!, body!), sender, ct),
            cancellationToken);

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

        return View(new NotifyTestEmailViewModel
        {
            MaxRecipients = abuse.TestSendMaxRecipients,
            BannerHeading = bannerHeading,
            BannerBody = bannerBody,
            BannerIsSuccess = bannerIsSuccess,
            Results = rows
        });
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
                _ => "Not sent: GOV.UK Notify rejected it"
            }
            : outcome.Refusal!.Limit switch
            {
                TemplateTestLimit.Address =>
                    $"Not sent: this address has had {outcome.Refusal.LimitValue} test emails in 24 hours",
                TemplateTestLimit.UserHour =>
                    $"Not sent: you have sent {outcome.Refusal.LimitValue} test emails in the last hour",
                TemplateTestLimit.UserDay =>
                    $"Not sent: you have sent {outcome.Refusal.LimitValue} test emails in 24 hours",
                _ =>
                    $"Not sent: this environment has sent {outcome.Refusal.LimitValue} test emails in 24 hours"
            };

        return new NotifyTestEmailRow { MaskedAddress = masked, Result = result };
    }
}
