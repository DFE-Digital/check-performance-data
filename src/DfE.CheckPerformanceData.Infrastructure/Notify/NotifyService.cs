using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The journey emails and the DLQ alert. Every recipient leaves one row in the email log with the
// final outcome of its send (after any retries), including on hosts where the client is the
// console fake: there the email is still written to the application log, and its row says why it
// was not sent.
public class NotifyService : INotifyService
{
    /// <summary>The email log's label for the dead-letter queue alert.</summary>
    public const string DlqThresholdTemplateKey = "DlqThreshold";

    private readonly INotifyEmailClient _client;
    private readonly NotifySettings _settings;
    private readonly ILogger<NotifyService> _logger;
    private readonly IEmailLog _emailLog;
    private readonly ResiliencePipeline? _resiliencePipeline;
    private readonly JourneyNotifyMode _mode;

    public NotifyService(
        INotifyEmailClient client,
        IOptions<NotifySettings> settings,
        ILogger<NotifyService> logger,
        IEmailLog emailLog,
        ResiliencePipeline? resiliencePipeline = null,
        JourneyNotifyMode? mode = null)
    {
        _client = client;
        _settings = settings.Value;
        _logger = logger;
        _emailLog = emailLog;
        _resiliencePipeline = resiliencePipeline;
        _mode = mode ?? JourneyNotifyMode.Real;
    }

    public async Task SendNotificationsAsync(
        string referenceNumber,
        string deadline,
        IReadOnlyCollection<string> recipientEmails,
        NotificationType notificationType,
        EmailSubstitutions substitutions,
        string? url = null,
        IReadOnlyCollection<string>? referenceNumbers = null)
    {
        var (templateId, settingName) = TemplateFor(notificationType);
        var subject = SubjectFor(notificationType);

        // A template id that is not configured in an environment (content and runbook:
        // docs/results-enquiry.md, "Confirmation email") would otherwise be sent to Notify once
        // per recipient and rejected once per recipient. One warning is the useful signal, and it
        // keeps the caller's outcome independent of email delivery as this interface promises.
        // A mocked host carries on regardless: the console client needs no template id, and
        // writing the email to the application log is the whole point of it.
        if (string.IsNullOrWhiteSpace(templateId) && !_mode.IsMocked)
        {
            _logger.LogWarning(
                "No GOV.UK Notify template is configured for {NotificationType}; skipping {RecipientCount} " +
                "email(s) for ref {ReferenceNumber}. Set the corresponding Notify:*TemplateId setting.",
                notificationType, recipientEmails.Count, referenceNumber);

            var detail = $"No GOV.UK Notify template is configured for {notificationType}. Set Notify:{settingName}.";
            foreach (var email in recipientEmails)
            {
                var personalisation = BuildPersonalisation(
                    email, referenceNumber, deadline, url, referenceNumbers, notificationType, substitutions);
                await RecordAsync(
                    notificationType.ToString(), email, subject, templateId: null, personalisation,
                    EmailLogOutcome.NotSent, detail, messageId: null);
            }

            return;
        }

        _logger.LogInformation(
            "Sending {NotificationType} notifications for ref {ReferenceNumber} to {RecipientCount} recipient(s)",
            notificationType, referenceNumber, recipientEmails.Count);

        foreach (var email in recipientEmails)
        {
            var personalisation = BuildPersonalisation(
                email, referenceNumber, deadline, url, referenceNumbers, notificationType, substitutions);
            try
            {
                var result = await SendEmailAsync(email, templateId, personalisation);
                await RecordAttemptAsync(notificationType.ToString(), email, subject, templateId, personalisation, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to send {NotificationType} notification to {RecipientEmail} for ref {ReferenceNumber}",
                    notificationType, email, referenceNumber);
                await RecordAsync(
                    notificationType.ToString(), email, subject, templateId, personalisation,
                    EmailLogOutcome.Failed, EmailLogRecording.FailureDetail(ex), messageId: null);
            }
        }
    }

    public async Task SendDlqThresholdEmailAsync(string toEmail, int dlqDepth, int threshold)
    {
        const string subject = "Dead-letter queue alert";
        var personalisation = new Dictionary<string, object>
        {
            ["dlq_depth"] = dlqDepth,
            ["threshold"] = threshold
        };

        try
        {
            _logger.LogInformation(
                "Sending Dead-letter Queue Threshold email to {ToEmail}",
                toEmail);

            var result = await _client.SendEmailAsync(
                toEmail,
                _settings.DlqThresholdTemplateId,
                personalisation: personalisation);
            await RecordAttemptAsync(
                DlqThresholdTemplateKey, toEmail, subject, _settings.DlqThresholdTemplateId, personalisation, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send DLQ threshold notification to {RecipientEmail}",
                toEmail);
            await RecordAsync(
                DlqThresholdTemplateKey, toEmail, subject, _settings.DlqThresholdTemplateId, personalisation,
                EmailLogOutcome.Failed, EmailLogRecording.FailureDetail(ex), messageId: null);
        }
    }

    /// <summary>The configured template id for a journey email, and the setting that holds it.</summary>
    private (string? TemplateId, string SettingName) TemplateFor(NotificationType notificationType) =>
        notificationType switch
        {
            NotificationType.SubmissionConfirmed =>
                (_settings.SubmissionNotificationTemplateId, nameof(NotifySettings.SubmissionNotificationTemplateId)),
            NotificationType.BulkSubmissionConfirmed =>
                (_settings.BulkSubmissionNotificationTemplateId, nameof(NotifySettings.BulkSubmissionNotificationTemplateId)),
            NotificationType.DataCheckConfirmed =>
                (_settings.PupilDataCheckConfirmTemplateId, nameof(NotifySettings.PupilDataCheckConfirmTemplateId)),
            NotificationType.AmendmentWithdrawn =>
                (_settings.WithdrawNotificationTemplateId, nameof(NotifySettings.WithdrawNotificationTemplateId)),
            NotificationType.DataCheckWithdrawn =>
                (_settings.PupilDataCheckWithdrawTemplateId, nameof(NotifySettings.PupilDataCheckWithdrawTemplateId)),
            NotificationType.ResultsEnquirySubmitted =>
                (_settings.ResultsEnquirySubmittedTemplateId, nameof(NotifySettings.ResultsEnquirySubmittedTemplateId)),
            _ => throw new ArgumentOutOfRangeException(nameof(notificationType))
        };

    /// <summary>What the email log shows as the subject: the real one lives in the Notify template.</summary>
    public static string SubjectFor(NotificationType notificationType) => notificationType switch
    {
        NotificationType.SubmissionConfirmed => "Submission confirmed",
        NotificationType.BulkSubmissionConfirmed => "Bulk submission confirmed",
        NotificationType.DataCheckConfirmed => "Data check confirmed",
        NotificationType.AmendmentWithdrawn => "Amendment withdrawn",
        NotificationType.DataCheckWithdrawn => "Data check withdrawn",
        NotificationType.ResultsEnquirySubmitted => "Results enquiry submitted",
        _ => notificationType.ToString()
    };

    private static Dictionary<string, object> BuildPersonalisation(
        string toEmail,
        string refNumber,
        string deadline,
        string? url,
        IReadOnlyCollection<string>? referenceNumbers,
        NotificationType notificationType,
        EmailSubstitutions substitutions)
    {
        var personalisation = new Dictionary<string, object>
        {
            { "email address", toEmail },
            { "ref number", refNumber }
        };

        // The enquiry template (AB#298309) declares only ((ref number)): an enquiry has no
        // deadline — it is not something the school must come back and finish — so the key is
        // gated per type exactly as "ce name" and "learner noun" are below.
        if (notificationType is not NotificationType.ResultsEnquirySubmitted)
        {
            personalisation["deadline"] = deadline;
        }

        if (notificationType is not NotificationType.ResultsEnquirySubmitted
            && !string.IsNullOrEmpty(url))
        {
            personalisation["submit others url"] = url;
        }

        if (notificationType is not NotificationType.ResultsEnquirySubmitted
            && referenceNumbers is { Count: > 0 })
        {
            // Notify renders newline-joined text as separate lines / bullet items.
            personalisation["references"] = string.Join("\n", referenceNumbers);
        }

        // GOV.UK Notify fails the whole send when a template placeholder is missing from the
        // personalisation ("Missing personalisation", 400) and silently ignores extra keys. The
        // per-type gating here keeps the documented contract exact anyway: the runbook in
        // docs/results-enquiry.md must list every key a template may declare, and a template must
        // not be able to depend on a key the code might stop sending. Gate any new key per
        // notification type; never rely on a caller happening to pass null or empty.
        if (notificationType is not NotificationType.ResultsEnquirySubmitted)
        {
            personalisation["ce name"] = substitutions.CeName;
        }

        if (notificationType is NotificationType.DataCheckConfirmed
            or NotificationType.DataCheckWithdrawn
            or NotificationType.AmendmentWithdrawn)
        {
            personalisation["learner noun"] = substitutions.LearnerNoun;
        }

        if (notificationType is not NotificationType.ResultsEnquirySubmitted
            && !string.IsNullOrEmpty(substitutions.TurnaroundCommitment))
        {
            personalisation["turnaround commitment"] = substitutions.TurnaroundCommitment;
        }

        return personalisation;
    }

    // Retries happen inside the pipeline, so whatever comes out of here (a result or the last
    // exception) is the final outcome, and the caller records exactly one row for it.
    private async Task<NotifySendResult> SendEmailAsync(
        string toEmail, string? templateId, Dictionary<string, object> personalisation)
    {
        if (_resiliencePipeline is not null)
        {
            return await _resiliencePipeline.ExecuteAsync(
                async ct => await _client.SendEmailAsync(toEmail, templateId ?? string.Empty, personalisation),
                CancellationToken.None);
        }

        return await _client.SendEmailAsync(toEmail, templateId ?? string.Empty, personalisation);
    }

    // A mocked host's console client "succeeds" without sending anything, so its row is NotSent
    // with the reason, and no message id (the fake one it hands back means nothing).
    private Task RecordAttemptAsync(
        string templateKey, string email, string subject, string? templateId,
        Dictionary<string, object> personalisation, NotifySendResult result) =>
        _mode.IsMocked
            ? RecordAsync(templateKey, email, subject, templateId, personalisation,
                EmailLogOutcome.NotSent, _mode.MockReason, messageId: null)
            : RecordAsync(templateKey, email, subject, templateId, personalisation,
                EmailLogOutcome.Sent, detail: null, result?.Id);

    private Task RecordAsync(
        string templateKey, string email, string subject, string? templateId,
        Dictionary<string, object> personalisation, EmailLogOutcome outcome, string? detail, string? messageId) =>
        _emailLog.TryRecordAsync(
            new EmailLogRecord(
                EmailLogSource.Journey, templateKey, email, subject,
                string.IsNullOrWhiteSpace(templateId) ? null : templateId,
                EmailLogRecording.Snapshot(personalisation), ClientReference: null, UnsubscribeUrl: null,
                outcome, detail, messageId),
            _logger);
}
