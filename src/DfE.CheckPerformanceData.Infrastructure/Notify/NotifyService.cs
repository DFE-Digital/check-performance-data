using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

public class NotifyService : INotifyService
{
    private readonly INotifyEmailClient _client;
    private readonly NotifySettings _settings;
    private readonly ILogger<NotifyService> _logger;
    private readonly ResiliencePipeline? _resiliencePipeline;

    public NotifyService(
        INotifyEmailClient client,
        IOptions<NotifySettings> settings,
        ILogger<NotifyService> logger,
        ResiliencePipeline? resiliencePipeline = null)
    {
        _client = client;
        _settings = settings.Value;
        _logger = logger;
        _resiliencePipeline = resiliencePipeline;
    }

    public async Task SendNotificationsAsync(
        string referenceNumber,
        string deadline,
        IReadOnlyCollection<string> recipientEmails,
        NotificationType notificationType,
        EmailSubstitutions substitutions,
        string? url = null,
        IReadOnlyCollection<BulkSubmissionReference>? references = null)
    {
        var templateId = notificationType switch
        {
            NotificationType.SubmissionConfirmed => _settings.SubmissionNotificationTemplateId,
            NotificationType.BulkSubmissionConfirmed => _settings.BulkSubmissionNotificationTemplateId,
            NotificationType.DataCheckConfirmed => _settings.PupilDataCheckConfirmTemplateId,
            NotificationType.AmendmentWithdrawn => _settings.WithdrawNotificationTemplateId,
            NotificationType.DataCheckWithdrawn => _settings.PupilDataCheckWithdrawTemplateId,
            NotificationType.ResultsEnquirySubmitted => _settings.ResultsEnquirySubmittedTemplateId,
            _ => throw new ArgumentOutOfRangeException(nameof(notificationType))
        };

        // A template id that is not configured in an environment (content and runbook:
        // docs/technical/journeys/results-enquiry.md, "Confirmation email") would otherwise be sent to Notify once
        // per recipient and rejected once per recipient. One warning is the useful signal, and it
        // keeps the caller's outcome independent of email delivery as this interface promises.
        if (string.IsNullOrWhiteSpace(templateId))
        {
            _logger.LogWarning(
                "No GOV.UK Notify template is configured for {NotificationType}; skipping {RecipientCount} " +
                "email(s) for ref {ReferenceNumber}. Set the corresponding Notify:*TemplateId setting.",
                notificationType, recipientEmails.Count, referenceNumber);
            return;
        }

        _logger.LogInformation(
            "Sending {NotificationType} notifications for ref {ReferenceNumber} to {RecipientCount} recipient(s)",
            notificationType, referenceNumber, recipientEmails.Count);

        foreach (var email in recipientEmails)
        {
            try
            {
                await SendEmailAsync(email, referenceNumber, deadline, templateId, url, references, notificationType, substitutions);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to send {NotificationType} notification to {RecipientEmail} for ref {ReferenceNumber}",
                    notificationType, email, referenceNumber);
            }
        }
    }

    public async Task<bool> SendDlqThresholdEmailAsync(string toEmail, int dlqDepth, int threshold)
    {
        try
        {
            var personalisation = new Dictionary<string, object>
            {
                ["dlq_depth"] = dlqDepth,
                ["threshold"] = threshold
            };

            _logger.LogInformation(
                "Sending Dead-letter Queue Threshold email to {ToEmail}",
                toEmail);

            await _client.SendEmailAsync(
                toEmail,
                _settings.DlqThresholdTemplateId,
                personalisation: personalisation);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send DLQ threshold notification to {RecipientEmail}",
                toEmail);
            return false;
        }
    }

    private async Task SendEmailAsync(
        string toEmail,
        string refNumber,
        string deadline,
        string templateId,
        string? url,
        IReadOnlyCollection<BulkSubmissionReference>? references,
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

        if (notificationType is NotificationType.BulkSubmissionConfirmed
            && references is { Count: > 0 })
        {
            // Notify renders newline-joined text as separate lines / bullet items. The en-dash
            // bullet format lives here, beside the other personalisation keys, so a template
            // change edits this class only.
            personalisation["references"] = string.Join(
                "\n",
                references.Select(r => $"{r.ReferenceNumber} – {r.PupilName} – {r.RequestType}"));
        }

        // The bulk template declares ((number of requests)); the single-request template does not,
        // so the key is gated per type (FR-006). The count derives from the item list, so it can
        // never disagree with the bullets above.
        if (notificationType is NotificationType.BulkSubmissionConfirmed
            && references is { Count: > 0 })
        {
            personalisation["number of requests"] = references.Count.ToString(CultureInfo.InvariantCulture);
        }

        // GOV.UK Notify fails the whole send when a template placeholder is missing from the
        // personalisation ("Missing personalisation", 400) and silently ignores extra keys. The
        // per-type gating here keeps the documented contract exact anyway: the runbook in
        // docs/technical/journeys/results-enquiry.md must list every key a template may declare, and a template must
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

        // The bulk template declares ((turnaround commitment)) unconditionally, so the key is
        // always sent for it — an empty window commitment renders a blank line, but a missing
        // key fails the whole Notify send. The other templates keep the omission rule: the key
        // is sent only when the window sets one, because their wording treats it as optional.
        if (notificationType is NotificationType.BulkSubmissionConfirmed
            || (notificationType is not NotificationType.ResultsEnquirySubmitted
                && !string.IsNullOrEmpty(substitutions.TurnaroundCommitment)))
        {
            personalisation["turnaround commitment"] = substitutions.TurnaroundCommitment;
        }

        if (_resiliencePipeline is not null)
        {
            await _resiliencePipeline.ExecuteAsync(
                async ct => await _client.SendEmailAsync(toEmail, templateId, personalisation),
                CancellationToken.None);
        }
        else
        {
            await _client.SendEmailAsync(toEmail, templateId, personalisation);
        }
    }
}