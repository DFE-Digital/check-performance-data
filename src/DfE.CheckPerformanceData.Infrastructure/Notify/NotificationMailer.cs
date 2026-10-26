using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The module's own outbound mail. Resolves a channel per call from INotifyRuntime rather than
// holding a single client and identity for the process's whole lifetime, so a key an admin just
// entered, or the sending switch, takes effect on the very next send with no restart. Nothing
// here throws, because every caller is a public form or a background job for which a Notify
// outage must not become an error page or a lost row.
public sealed class NotificationMailer : INotificationMailer
{
    private readonly INotifyRuntime _runtime;
    private readonly NotifySettings _settings;
    private readonly IEmailTemplateService _templates;
    private readonly IEmailLog _emailLog;
    private readonly ILogger<NotificationMailer> _logger;

    // The email log's labels for this mailer's two templates. The list confirmation fallback has no
    // subject of its own (the interim Notify template holds it), so its rows carry this label.
    public const string GenericTemplateKey = "Generic";
    public const string ListSignupConfirmationTemplateKey = "ListSignupConfirmation";
    public const string ListSignupConfirmationSubject = "Mailing list confirmation";
    private const string ListSignupClientReference = "list-signup-confirmation";

    public NotificationMailer(
        INotifyRuntime runtime,
        IOptions<NotifySettings> settings,
        IEmailTemplateService templates,
        IEmailLog emailLog,
        ILogger<NotificationMailer> logger)
    {
        _runtime = runtime;
        _settings = settings.Value;
        _templates = templates;
        _emailLog = emailLog;
        _logger = logger;
    }

    public async Task<bool> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, SubscriberNames? names = null,
        CancellationToken cancellationToken = default)
    {
        var subscriberNames = names ?? SubscriberNames.None;

        // The CMS template, once an administrator has published it, is what actually gets sent —
        // the confirmation email is authored in the admin area rather than hard-coded here.
        var rendered = await _templates.RenderPublishedAsync(
            EmailTemplateCatalogue.ListSignupConfirmationKey,
            new Dictionary<string, string?>
            {
                ["ListName"] = listName,
                ["ConfirmUrl"] = Absolute(confirmUrl),
                ["FirstName"] = subscriberNames.First,
                ["LastName"] = subscriberNames.Last
            },
            cancellationToken);

        // What the interim Notify template takes. Recorded with the rows this method writes itself,
        // so a resend can rebuild the same email whichever way it was originally meant to go.
        var fallbackPersonalisation = new Dictionary<string, object>
        {
            ["list name"] = listName,
            ["confirm url"] = Absolute(confirmUrl)
        };

        if (rendered is not null)
        {
            if (!rendered.IsSendable)
            {
                var rejected = string.Join(", ", rendered.RejectedLinks);
                _logger.LogWarning(
                    "The published mailing-list confirmation template rejected a link ({RejectedLinks}); " +
                    "no email was sent.", rejected);
                await RecordListConfirmationAsync(
                    email, templateId: null, fallbackPersonalisation, EmailLogOutcome.NotSent,
                    $"The published mailing list confirmation template contains a link that is not allowed: {rejected}",
                    messageId: null);
                return false;
            }

            // Recorded by the generic path itself, as one row.
            var outcome = await SendGenericTemplateAsync(
                email, rendered.Subject, rendered.Body, unsubscribeUrl: null,
                clientReference: ListSignupClientReference, cancellationToken);
            return outcome.Succeeded;
        }

        // Interim fallback, only reached when nothing is published yet: belongs to the Notify
        // service the deployment's own configuration names, not to an admin-entered key from a
        // possibly different service — so it still goes through the Delivery channel (mocked
        // whenever direct sends are), but always with this configured id rather than the
        // channel's effective template id.
        var templateId = _settings.ListSignupConfirmTemplateId;
        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, cancellationToken);

        if (channel.IsMocked)
        {
            _logger.LogInformation(
                "Mailing-list confirmation for {ListName} logged, not sent ({Reason}).",
                listName, channel.MockReason);
        }

        if (string.IsNullOrWhiteSpace(templateId))
        {
            _logger.LogWarning(
                "No GOV.UK Notify template is configured for mailing-list confirmations; no email " +
                "was sent. Set Notify:ListSignupConfirmTemplateId.");
            await RecordListConfirmationAsync(
                email, templateId: null, fallbackPersonalisation, EmailLogOutcome.NotSent,
                "No GOV.UK Notify template is configured for mailing list confirmations. " +
                "Set Notify:ListSignupConfirmTemplateId.",
                messageId: null);
            return false;
        }

        try
        {
            var response = await channel.Client.SendEmailAsync(
                email,
                templateId,
                fallbackPersonalisation,
                clientReference: ListSignupClientReference,
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                sanitiseContentFor: null);

            await RecordListConfirmationAsync(
                email, templateId, fallbackPersonalisation,
                channel.IsMocked ? EmailLogOutcome.NotSent : EmailLogOutcome.Sent,
                channel.IsMocked ? MockedDetail(channel) : null,
                channel.IsMocked ? null : response.Id);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a mailing-list confirmation email.");
            await RecordListConfirmationAsync(
                email, templateId, fallbackPersonalisation, EmailLogOutcome.Failed,
                EmailLogRecording.FailureDetail(ex), messageId: null);
            return false;
        }
    }

    private Task RecordListConfirmationAsync(
        string email, string? templateId, Dictionary<string, object> personalisation,
        EmailLogOutcome outcome, string? detail, string? messageId) =>
        _emailLog.TryRecordAsync(
            new EmailLogRecord(
                EmailLogSource.Module, ListSignupConfirmationTemplateKey, email, ListSignupConfirmationSubject,
                templateId, EmailLogRecording.Snapshot(personalisation), ListSignupClientReference,
                UnsubscribeUrl: null, outcome, detail, messageId),
            _logger);

    public Task<NotifySendOutcome> SendRenderedAsync(
        string email,
        string subject,
        string body,
        string? unsubscribeUrl,
        string? clientReference,
        CancellationToken cancellationToken = default) =>
        SendGenericTemplateAsync(email, subject, body, unsubscribeUrl, clientReference, cancellationToken);

    // The single code path every generic-template send goes through, so the list confirmation
    // (once it has a published CMS template) and page-change notifications cannot drift apart in
    // how they call Notify.
    private async Task<NotifySendOutcome> SendGenericTemplateAsync(
        string email, string subject, string body, string? unsubscribeUrl, string? clientReference,
        CancellationToken cancellationToken)
    {
        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, cancellationToken);
        var personalisation = new Dictionary<string, object>
        {
            ["subject"] = subject,
            ["body"] = body
        };
        var absoluteUnsubscribeUrl = string.IsNullOrWhiteSpace(unsubscribeUrl) ? null : Absolute(unsubscribeUrl);

        Task Record(EmailLogOutcome outcome, string? detail, string? messageId) =>
            _emailLog.TryRecordAsync(
                new EmailLogRecord(
                    EmailLogSource.Module, GenericTemplateKey, email, subject, channel.TemplateId,
                    EmailLogRecording.Snapshot(personalisation), clientReference, absoluteUnsubscribeUrl,
                    outcome, detail, messageId),
                _logger);

        try
        {
            var response = await channel.Client.SendEmailAsync(
                email,
                channel.TemplateId ?? string.Empty,
                personalisation,
                clientReference: clientReference,
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                oneClickUnsubscribeUrl: absoluteUnsubscribeUrl,
                // Only the subject. Notify's sanitiser escapes every Markdown character in the named
                // placeholder and strips URLs from it — right for a subject line, and catastrophic
                // for ((body)), where it would flatten the administrator's headings and remove the
                // links they deliberately wrote, the unsubscribe link included. The body is escaped
                // at the interpolation boundary instead, and what Notify reports changing here acts
                // as a free canary on that escaper.
                sanitiseContentFor: ["subject"]);

            WarnIfSanitised(response);
            await Record(
                channel.IsMocked ? EmailLogOutcome.NotSent : EmailLogOutcome.Sent,
                channel.IsMocked ? MockedDetail(channel) : null,
                channel.IsMocked ? null : response.Id);

            return new NotifySendOutcome
            {
                Succeeded = true, MessageId = response.Id, Mocked = channel.IsMocked, MockReason = channel.MockReason
            };
        }
        catch (global::Notify.Exceptions.NotifyClientException ex)
        {
            // A 4xx is a bad request and will fail identically every time; a 5xx or a rate limit is
            // worth another go. Notify's client does not surface the status code as a property, so
            // the message is the only signal available — matched conservatively, so anything
            // unrecognised is treated as retryable rather than parked.
            var message = ex.Message ?? string.Empty;
            var permanent =
                message.Contains("400", StringComparison.Ordinal) ||
                message.Contains("403", StringComparison.Ordinal) ||
                message.Contains("ValidationError", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("BadRequestError", StringComparison.OrdinalIgnoreCase);

            _logger.LogError(ex, "GOV.UK Notify rejected a notification send.");
            await Record(EmailLogOutcome.Failed, message, messageId: null);
            return new NotifySendOutcome { Succeeded = false, Error = message, Retryable = !permanent };
        }
        // A rejected key fails identically on every retry until it's re-entered, so this is
        // permanent rather than falling through to the generic, retryable case below.
        catch (Exception ex) when (NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex))
        {
            _logger.LogError(ex, "GOV.UK Notify rejected the API key.");
            await Record(EmailLogOutcome.Failed, EmailLogRecording.RejectedKeyDetail, messageId: null);
            return new NotifySendOutcome
            {
                Succeeded = false, Error = EmailLogRecording.RejectedKeyDetail, Retryable = false
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a notification email.");
            await Record(EmailLogOutcome.Failed, ex.Message, messageId: null);
            return new NotifySendOutcome { Succeeded = false, Error = ex.Message, Retryable = true };
        }
    }

    // The same sentence the admin pages use for a "logged, not sent" email.
    private static string MockedDetail(NotifyChannel channel) =>
        channel.MockReason is { } reason
            ? NotifyMockReasonSentence.For(reason)
            : "GOV.UK Notify is not set up to send emails.";

    private void WarnIfSanitised(NotifySendResult response)
    {
        if (response.SanitisedContent is not { Count: > 0 }) return;

        // Notify altered something we thought was safe. Naming the fields (not just a count) is
        // what makes this a working canary on the escaper: which field changed says what to look at.
        _logger.LogWarning(
            "GOV.UK Notify sanitised {Fields} on an outgoing notification; the interpolation escaper " +
            "let something through.",
            string.Join(", ", response.SanitisedContent.Keys.OrderBy(k => k, StringComparer.Ordinal)));
    }

    private string Absolute(string path)
    {
        var baseUrl = _settings.LinkBaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl)) return path;
        return $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
    }

    // Blank reply-to configuration must reach Notify as null, not "" — an empty string is not a
    // valid emailReplyToId and Notify's own default reply-to only applies when the argument is null.
    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
