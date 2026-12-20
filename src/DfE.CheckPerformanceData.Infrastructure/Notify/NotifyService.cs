using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

    private const string DlqThresholdSubject = "Dead-letter queue alert";

    // The personalisation keys the email log keeps. Every admin with the email log grant can search
    // and read a row, so a key goes on this list only when its value holds no personal data about
    // anyone but the recipient. A new key stays out of the log until it is added here.
    // "references" is not on the list: it holds the pupil names of a bulk confirmation.
    private static readonly HashSet<string> KeysTheLogKeeps = new(StringComparer.Ordinal)
    {
        "email address", "ref number", "deadline", "submit others url", "ce name", "learner noun",
        "turnaround commitment", "number of requests", "dlq_depth", "threshold"
    };

    /// <summary>
    /// The journey emails that the log cannot rebuild, because a value the template needs is not
    /// kept in the log. The bulk confirmation lists pupil names.
    /// </summary>
    public static bool LogCannotRebuild(string templateKey) =>
        templateKey == nameof(NotificationType.BulkSubmissionConfirmed);

    /// <summary>
    /// The personalisation keys that hold personal data no console log may print: the recipient's
    /// address, and the bulk confirmation's list of pupil names.
    /// </summary>
    public static IReadOnlySet<string> KeysNoConsoleLogShows { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "email address", "references" };

    /// <summary>The copy of the personalisation that goes into the email log.</summary>
    public static Dictionary<string, object> ForTheLog(IReadOnlyDictionary<string, object> personalisation) =>
        personalisation.Where(kv => KeysTheLogKeeps.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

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
        IReadOnlyCollection<BulkSubmissionReference>? references = null)
    {
        var (templateId, settingName) = TemplateFor(notificationType);
        var subject = SubjectFor(notificationType);

        // A template id that is not configured in an environment (content and runbook:
        // docs/technical/journeys/results-enquiry.md, "Confirmation email") would otherwise be sent to Notify once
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
                    email, referenceNumber, deadline, url, references, notificationType, substitutions);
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
                email, referenceNumber, deadline, url, references, notificationType, substitutions);
            try
            {
                var result = await SendEmailAsync(email, templateId, personalisation);
                await RecordAttemptAsync(notificationType.ToString(), email, subject, templateId, personalisation, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Failed to send {NotificationType} notification to {MaskedRecipient} for ref {ReferenceNumber}: " +
                    "{ExceptionType}: {Error}",
                    notificationType, MaskForLog(email), referenceNumber,
                    ex.GetType().Name, SendErrorText.Redact(ex.Message));
                await RecordAsync(
                    notificationType.ToString(), email, subject, templateId, personalisation,
                    EmailLogOutcome.Failed, EmailLogRecording.FailureDetail(ex), messageId: null);
            }
        }
    }

    public async Task<bool> SendDlqThresholdEmailAsync(string toEmail, int dlqDepth, int threshold)
    {
        const string subject = DlqThresholdSubject;
        var personalisation = new Dictionary<string, object>
        {
            ["dlq_depth"] = dlqDepth,
            ["threshold"] = threshold
        };

        // The same guard as the journey emails: no template id means Notify would reject the call,
        // so say so in the log and report the alert as not sent. A mocked host carries on.
        if (string.IsNullOrWhiteSpace(_settings.DlqThresholdTemplateId) && !_mode.IsMocked)
        {
            _logger.LogWarning(
                "No GOV.UK Notify template is configured for the dead-letter alert; not sending it. " +
                "Set Notify:{SettingName}.", nameof(NotifySettings.DlqThresholdTemplateId));
            await RecordAsync(
                DlqThresholdTemplateKey, toEmail, subject, templateId: null, personalisation,
                EmailLogOutcome.NotSent,
                $"No GOV.UK Notify template is configured for the dead-letter alert. Set Notify:{nameof(NotifySettings.DlqThresholdTemplateId)}.",
                messageId: null);
            return false;
        }

        try
        {
            _logger.LogInformation(
                "Sending Dead-letter Queue Threshold email to {MaskedRecipient}",
                MaskForLog(toEmail));

            var result = await _client.SendEmailAsync(
                toEmail,
                _settings.DlqThresholdTemplateId,
                personalisation: personalisation);
            await RecordAttemptAsync(
                DlqThresholdTemplateKey, toEmail, subject, _settings.DlqThresholdTemplateId, personalisation, result);
            // A mocked host's console client "succeeds" without emailing anyone, so it is not an
            // accepted alert: the caller must not treat the alert as delivered.
            return !_mode.IsMocked;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Failed to send DLQ threshold notification to {MaskedRecipient}: {ExceptionType}: {Error}",
                MaskForLog(toEmail), ex.GetType().Name, SendErrorText.Redact(ex.Message));
            await RecordAsync(
                DlqThresholdTemplateKey, toEmail, subject, _settings.DlqThresholdTemplateId, personalisation,
                EmailLogOutcome.Failed, EmailLogRecording.FailureDetail(ex), messageId: null);
            return false;
        }
    }

    // The same steps as a first send — template check, the retry pipeline, one row for the final
    // outcome — but with the stored personalisation and whatever template id is configured now.
    public async Task<EmailResendResult> ResendAsync(
        string recipient,
        string templateKey,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken ct = default)
    {
        // Notify wants a value for every placeholder it declares; a value stored as null goes back
        // as an empty string rather than failing the whole send.
        var values = personalisation.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? string.Empty));

        if (!TryTemplateFor(templateKey, out var templateId, out var settingName, out var subject))
        {
            var unknown = $"There is no journey email called {templateKey}, so it cannot be resent.";
            await RecordAsync(templateKey, recipient, templateKey, templateId: null, values,
                EmailLogOutcome.NotSent, unknown, messageId: null);
            return new EmailResendResult(EmailLogOutcome.NotSent, unknown);
        }

        if (string.IsNullOrWhiteSpace(templateId) && !_mode.IsMocked)
        {
            var missing = $"No GOV.UK Notify template is configured for {templateKey}. Set Notify:{settingName}.";
            await RecordAsync(templateKey, recipient, subject, templateId: null, values,
                EmailLogOutcome.NotSent, missing, messageId: null);
            return new EmailResendResult(EmailLogOutcome.NotSent, missing);
        }

        try
        {
            var result = await SendEmailAsync(recipient, templateId, values);
            await RecordAttemptAsync(templateKey, recipient, subject, templateId, values, result);
            return _mode.IsMocked
                ? new EmailResendResult(EmailLogOutcome.NotSent, _mode.MockReason)
                : new EmailResendResult(EmailLogOutcome.Sent, null, result?.Id);
        }
        catch (Exception ex)
        {
            // The exception is not attached: Notify error text can repeat the address.
            _logger.LogError("Failed to resend a {TemplateKey} email to {MaskedRecipient}: {ExceptionType}: {Error}",
                templateKey, MaskForLog(recipient), ex.GetType().Name, SendErrorText.Redact(ex.Message));
            var detail = EmailLogRecording.FailureDetail(ex);
            await RecordAsync(templateKey, recipient, subject, templateId, values,
                EmailLogOutcome.Failed, detail, messageId: null);
            return new EmailResendResult(EmailLogOutcome.Failed, detail);
        }
    }

    // The application log names a recipient only in this masked form.
    private static string MaskForLog(string address) =>
        RecipientMask.Mask(EmailAddressNormaliser.Normalise(address));

    // A key the email log uses for a journey email: a NotificationType name or the DLQ alert's.
    // Numbers are refused, though Enum.TryParse would take them, because the log never stores one.
    private bool TryTemplateFor(
        string templateKey, out string? templateId, out string settingName, out string subject)
    {
        if (templateKey == DlqThresholdTemplateKey)
        {
            (templateId, settingName, subject) =
                (_settings.DlqThresholdTemplateId, nameof(NotifySettings.DlqThresholdTemplateId), DlqThresholdSubject);
            return true;
        }

        if (Enum.TryParse<NotificationType>(templateKey, out var type)
            && type.ToString() == templateKey)
        {
            (templateId, settingName) = TemplateFor(type);
            subject = SubjectFor(type);
            return true;
        }

        (templateId, settingName, subject) = (null, string.Empty, templateKey);
        return false;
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
                EmailLogRecording.Snapshot(ForTheLog(personalisation)), ClientReference: null, UnsubscribeUrl: null,
                outcome, detail, messageId),
            _logger);
}
