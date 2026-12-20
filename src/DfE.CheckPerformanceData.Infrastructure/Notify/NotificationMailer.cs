using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The module's own outbound mail. Resolves a channel per call from INotifyRuntime rather than
// holding a single client and identity for the process's whole lifetime, so a key an admin just
// entered, or the sending switch, takes effect on the very next send with no restart. A failure
// of the Notify call itself never throws: it is returned as an outcome, because every caller is a
// public form or a background job for which a Notify outage must not become an error page or a
// lost row. A failure before that call (reading the template or the settings) can throw. Then
// nothing was sent, and each caller handles it: the confirmation sender records it as not sent,
// the email log resender gives back its claim and revokes its links, and the page follow welcome
// reports it as not sent.
public sealed class NotificationMailer(
    INotifyRuntime runtime,
    IOptions<NotifySettings> settings,
    IEmailTemplateService templates,
    IEmailLog emailLog,
    ILogger<NotificationMailer> logger) : INotificationMailer
{
    private readonly NotifySettings _settings = settings.Value;

    // The email log's labels for this mailer's two templates. The list confirmation fallback has no
    // subject of its own (the interim Notify template holds it), so its rows carry this label.
    public const string GenericTemplateKey = "Generic";
    public const string ListSignupConfirmationTemplateKey = EmailLogTemplateKeys.ListSignupConfirmation;
    public const string ListSignupConfirmationSubject = "Mailing list confirmation";
    private const string ListSignupClientReference = EmailLogTemplateKeys.ListSignupConfirmationReference;
    public const string PageFollowConfirmationTemplateKey = EmailLogTemplateKeys.PageFollowConfirmation;
    public const string PageFollowWelcomeTemplateKey = EmailLogTemplateKeys.PageFollowWelcome;
    private const string PageFollowClientReference = EmailLogTemplateKeys.PageFollowConfirmationReference;
    private const string PageFollowWelcomeClientReference = EmailLogTemplateKeys.PageFollowWelcomeReference;

    public async Task<DirectSendResult> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, SubscriberNames? names = null,
        CancellationToken cancellationToken = default)
    {
        var subscriberNames = names ?? SubscriberNames.None;

        // The CMS template, once an administrator has published it, is what actually gets sent —
        // the confirmation email is authored in the admin area rather than hard-coded here.
        var rendered = await templates.RenderPublishedAsync(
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
                logger.LogWarning(
                    "The published mailing-list confirmation template rejected a link ({RejectedLinks}); " +
                    "no email was sent.", rejected);
                await RecordListConfirmationAsync(
                    email, templateId: null, fallbackPersonalisation, EmailLogOutcome.NotSent,
                    $"The published mailing list confirmation template contains a link that is not allowed: {rejected}",
                    messageId: null);
                return DirectSendResult.NotSent;
            }

            // Recorded by the generic path itself, as one row.
            var outcome = await SendGenericTemplateAsync(
                email, rendered.Subject, rendered.Body, unsubscribeUrl: null,
                clientReference: ListSignupClientReference, cancellationToken);
            return DirectResultFor(outcome);
        }

        // A mocked channel writes the email, link and all, to the application log, which is where a
        // mocked host's confirmation link is read from. It is still reported as mocked, not sent:
        // nobody got an email, so the link must not count as emailed.
        var (result, _) = await SendListConfirmationFallbackAsync(email, fallbackPersonalisation, cancellationToken);
        return result;
    }

    public async Task<DirectSendResult> SendPageFollowConfirmationAsync(
        string email, string pageTitle, string confirmUrl, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = pageTitle,
            ["ConfirmUrl"] = Absolute(confirmUrl)
        };
        var (result, _) = await SendPageFollowConfirmationCoreAsync(email, values, cancellationToken);
        return result;
    }

    public async Task<DirectSendResult> SendPageFollowWelcomeAsync(
        string email, string pageTitle, string pagePath, string unsubscribePath,
        CancellationToken cancellationToken = default)
    {
        var values = PageChangedEmailValues.ForWelcome(pageTitle, pagePath, unsubscribePath, _settings.LinkBaseUrl);
        var (result, _) = await SendPageFollowWelcomeCoreAsync(email, values, cancellationToken);
        return result;
    }

    public Task LogPageFollowWelcomeNotSentAsync(
        string email, string pageTitle, string pagePath, NotifyMockReason reason,
        CancellationToken cancellationToken = default)
    {
        // The unsubscribe link is the masked form a stored row holds, so no token exists for an
        // email that never went. A resend from the email log mints a live one.
        var values = PageChangedEmailValues.ForWelcome(
            pageTitle, pagePath, EmailLinkRedaction.UnsubscribePath(EmailLinkRedaction.Marker), _settings.LinkBaseUrl);
        return emailLog.TryRecordAsync(
            new EmailLogRecord(
                EmailLogSource.Module, PageFollowWelcomeTemplateKey, email, "Page follow welcome",
                TemplateId: null,
                EmailLogRecording.Snapshot(values.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? string.Empty))),
                PageFollowWelcomeClientReference, UnsubscribeUrl: values.GetValueOrDefault("UnsubscribeUrl"),
                EmailLogOutcome.NotSent, NotifyMockReasonSentence.For(reason), NotifyMessageId: null),
            logger);
    }

    public async Task<EmailResendResult> ResendPageFollowWelcomeAsync(
        string email, IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default)
    {
        // The stored values are what the first attempt rendered with, the links already absolute.
        // The email log resender has put a fresh token in each link.
        var values = new Dictionary<string, string?>(personalisation);
        var (_, result) = await SendPageFollowWelcomeCoreAsync(email, values, cancellationToken);
        return result;
    }

    private async Task<(DirectSendResult Direct, EmailResendResult Result)> SendPageFollowWelcomeCoreAsync(
        string email, Dictionary<string, string?> values, CancellationToken cancellationToken)
    {
        // Rendering the email and finding the channel run before the Notify call, so a failure here
        // certainly sent nothing. It is reported as NotSent, never thrown: the caller then ends the
        // link and gives back the wait. A failure of the Notify call itself is NotSent or
        // MayHaveGone (see SendGenericTemplateAsync).
        RenderedTemplate? rendered = null;
        NotifyChannel? channel = null;
        string? preSendFailure = null;
        try
        {
            rendered = await templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey, values, cancellationToken);
            if (rendered is { IsSendable: true })
            {
                channel = await runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            rendered = null;
            preSendFailure = $"The page follow welcome could not be prepared for sending: {ex.GetType().Name}.";
        }

        // The template is seeded at start-up, so this is reached only when an administrator has
        // taken it out of use, or it has a link that is not allowed. The follow itself is kept.
        string? notSent = rendered switch
        {
            _ when preSendFailure is not null => preSendFailure,
            null => "No page follow welcome template is published.",
            { IsSendable: false } => "The published page follow welcome template contains a link that is not allowed: "
                                     + string.Join(", ", rendered.RejectedLinks),
            _ => null
        };

        var unsubscribeUrl = values.GetValueOrDefault("UnsubscribeUrl");
        if (notSent is not null)
        {
            logger.LogWarning("A page follow welcome was not sent: {Reason}", notSent);
            await emailLog.TryRecordAsync(
                new EmailLogRecord(
                    EmailLogSource.Module, PageFollowWelcomeTemplateKey, email, "Page follow welcome",
                    TemplateId: null,
                    EmailLogRecording.Snapshot(values.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? string.Empty))),
                    PageFollowWelcomeClientReference, UnsubscribeUrl: unsubscribeUrl,
                    EmailLogOutcome.NotSent, notSent, NotifyMessageId: null),
                logger);
            return (DirectSendResult.NotSent, new EmailResendResult(EmailLogOutcome.NotSent, notSent));
        }

        var outcome = await SendGenericTemplateAsync(
            channel!, email, rendered!.Subject, rendered.Body, unsubscribeUrl,
            clientReference: PageFollowWelcomeClientReference, cancellationToken);
        return (DirectResultFor(outcome), ResendResultFor(outcome));
    }

    public async Task<EmailResendResult> ResendPageFollowConfirmationAsync(
        string email,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default)
    {
        // The stored values are what the first attempt rendered with, the confirm url already absolute.
        // The email log resender has put a fresh token in it.
        var values = new Dictionary<string, string?>(personalisation);
        var (_, result) = await SendPageFollowConfirmationCoreAsync(email, values, cancellationToken);
        return result;
    }

    private async Task<(DirectSendResult Direct, EmailResendResult Result)> SendPageFollowConfirmationCoreAsync(
        string email, Dictionary<string, string?> values, CancellationToken cancellationToken)
    {
        var rendered = await templates.RenderPublishedAsync(
            EmailTemplateCatalogue.PageFollowConfirmationKey, values, cancellationToken);

        // The template is seeded at start-up, so this is reached only when an administrator has
        // taken it out of use, or it has a link that is not allowed. Nothing else can send it.
        string? notSent = rendered switch
        {
            null => "No page follow confirmation template is published.",
            { IsSendable: false } => "The published page follow confirmation template contains a link that is not allowed: "
                                     + string.Join(", ", rendered.RejectedLinks),
            _ => null
        };

        if (notSent is not null)
        {
            logger.LogWarning("A page follow confirmation was not sent: {Reason}", notSent);
            await emailLog.TryRecordAsync(
                new EmailLogRecord(
                    EmailLogSource.Module, PageFollowConfirmationTemplateKey, email, "Page follow confirmation",
                    TemplateId: null,
                    EmailLogRecording.Snapshot(values.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? string.Empty))),
                    PageFollowClientReference, UnsubscribeUrl: null, EmailLogOutcome.NotSent, notSent, NotifyMessageId: null),
                logger);
            return (DirectSendResult.NotSent, new EmailResendResult(EmailLogOutcome.NotSent, notSent));
        }

        var outcome = await SendGenericTemplateAsync(
            email, rendered!.Subject, rendered.Body, unsubscribeUrl: null,
            clientReference: PageFollowClientReference, cancellationToken);
        return (DirectResultFor(outcome), ResendResultFor(outcome));
    }

    // How a send through the generic path is reported back to a caller that sends straight away.
    // A mocked send succeeded as far as the mailer is concerned, but no email went.
    private static DirectSendResult DirectResultFor(NotifySendOutcome outcome) => outcome switch
    {
        { Succeeded: true, Mocked: true } => DirectSendResult.Mocked,
        { Succeeded: true } => DirectSendResult.Sent,
        { NotSent: true } => DirectSendResult.NotSent,
        _ => DirectSendResult.MayHaveGone
    };

    // How a send through the generic path is reported back to a resend: a failure keeps its
    // reason, and a mocked channel counts as not sent, with why.
    private static EmailResendResult ResendResultFor(NotifySendOutcome outcome)
    {
        if (!outcome.Succeeded)
        {
            return new EmailResendResult(
                EmailLogOutcome.Failed,
                outcome.Error is null ? null : EmailLogRecording.DescribeNotifyError(outcome.Error));
        }

        return outcome.Mocked
            ? new EmailResendResult(
                EmailLogOutcome.NotSent,
                outcome.MockReason is { } reason
                    ? NotifyMockReasonSentence.For(reason)
                    : "GOV.UK Notify is not set up to send emails.")
            : new EmailResendResult(EmailLogOutcome.Sent, null, outcome.MessageId);
    }

    public async Task<EmailResendResult> ResendListConfirmationAsync(
        string email,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default)
    {
        // The stored values are what the first attempt handed Notify, the confirm url already
        // absolute. The email log resender has put a fresh token in it, so they go back as they are.
        var values = personalisation.ToDictionary(kv => kv.Key, kv => (object)(kv.Value ?? string.Empty));

        // A resend behaves as a first send would now: once a CMS template is published, it goes
        // through that template, even when the row was logged on the fallback path. The names were
        // not stored with the row, so they are left empty.
        var rendered = await templates.RenderPublishedAsync(
            EmailTemplateCatalogue.ListSignupConfirmationKey,
            new Dictionary<string, string?>
            {
                ["ListName"] = personalisation.GetValueOrDefault("list name"),
                ["ConfirmUrl"] = personalisation.GetValueOrDefault("confirm url"),
                ["FirstName"] = null,
                ["LastName"] = null
            },
            cancellationToken);
        if (rendered is not null)
        {
            if (!rendered.IsSendable)
            {
                var rejected = string.Join(", ", rendered.RejectedLinks);
                var detail =
                    $"The published mailing list confirmation template contains a link that is not allowed: {rejected}";
                await RecordListConfirmationAsync(
                    email, templateId: null, values, EmailLogOutcome.NotSent, detail, messageId: null);
                return new EmailResendResult(EmailLogOutcome.NotSent, detail);
            }

            return ResendResultFor(await SendGenericTemplateAsync(
                email, rendered.Subject, rendered.Body, unsubscribeUrl: null,
                clientReference: ListSignupClientReference, cancellationToken));
        }

        var (_, result) = await SendListConfirmationFallbackAsync(email, values, cancellationToken);
        return result;
    }

    // Interim fallback, only reached when nothing is published yet (or on a resend from the email
    // log). Its template id comes from the deployment's own configuration, so it exists only in the
    // Notify service that configured key belongs to. The channel's client uses the effective key,
    // which an administrator can have replaced with a key for a different service, where this id
    // is missing or is another template. So when an admin key is in use, nothing is sent (a
    // mocked channel sends nothing anyway, so it still logs as before).
    private async Task<(DirectSendResult Direct, EmailResendResult Result)> SendListConfirmationFallbackAsync(
        string email, Dictionary<string, object> personalisation, CancellationToken cancellationToken)
    {
        var templateId = _settings.ListSignupConfirmTemplateId;
        var channel = await runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, cancellationToken);

        if (!channel.IsMocked
            && (await runtime.GetStateAsync(cancellationToken)).KeySource == ValueSource.Admin)
        {
            const string adminKeyDetail =
                "This email uses the built-in template, which belongs to the service in the app settings. " +
                "It cannot be sent while a different Notify key is in use. Publish the mailing list " +
                "confirmation template, or remove the Notify key saved in the admin settings.";
            logger.LogWarning(
                "A mailing-list confirmation was not sent: the built-in template belongs to the configured " +
                "Notify service, but an admin-entered key is in use.");
            await RecordListConfirmationAsync(
                email, templateId: null, personalisation, EmailLogOutcome.NotSent, adminKeyDetail, messageId: null);
            return (DirectSendResult.NotSent, new EmailResendResult(EmailLogOutcome.NotSent, adminKeyDetail));
        }

        if (channel.IsMocked)
        {
            logger.LogInformation(
                "Mailing-list confirmation for {ListName} logged, not sent ({Reason}).",
                personalisation.GetValueOrDefault("list name"), channel.MockReason);
        }

        if (string.IsNullOrWhiteSpace(templateId))
        {
            logger.LogWarning(
                "No GOV.UK Notify template is configured for mailing-list confirmations; no email " +
                "was sent. Set Notify:ListSignupConfirmTemplateId.");
            const string detail =
                "No GOV.UK Notify template is configured for mailing list confirmations. " +
                "Set Notify:ListSignupConfirmTemplateId.";
            await RecordListConfirmationAsync(
                email, templateId: null, personalisation, EmailLogOutcome.NotSent, detail, messageId: null);
            return (DirectSendResult.NotSent, new EmailResendResult(EmailLogOutcome.NotSent, detail));
        }

        // An administrator types the list name, and the interim template puts it into a Markdown
        // body. So it goes to Notify escaped, and the log keeps it as typed for a later resend.
        var toSend = new Dictionary<string, object>(personalisation);
        if (toSend.TryGetValue("list name", out var listName))
            toSend["list name"] = NotifyMarkdownEscaper.Escape(listName?.ToString());

        try
        {
            var response = await channel.Client.SendEmailAsync(
                email,
                templateId,
                toSend,
                clientReference: ListSignupClientReference,
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                sanitiseContentFor: null);

            var result = channel.IsMocked
                ? new EmailResendResult(EmailLogOutcome.NotSent, MockedDetail(channel))
                : new EmailResendResult(EmailLogOutcome.Sent, null, response.Id);
            await RecordListConfirmationAsync(
                email, templateId, personalisation, result.Outcome, result.Detail, result.NotifyMessageId);
            return (channel.IsMocked ? DirectSendResult.Mocked : DirectSendResult.Sent, result);
        }
        catch (Exception ex)
        {
            // The exception is not passed to the logger: its message can hold the address. The type and a
            // masked message are enough to start an investigation.
            logger.LogError(
                "Failed to send a mailing-list confirmation email. {ExceptionType}: {Error}",
                ex.GetType().Name, SendErrorText.Redact(ex.Message));
            var detail = EmailLogRecording.FailureDetail(ex);
            await RecordListConfirmationAsync(
                email, templateId, personalisation, EmailLogOutcome.Failed, detail, messageId: null);
            // Read the same way as the generic path: a 4xx answer or a rejected key did not send the
            // email; a 5xx, a timeout or a network error can come after Notify accepted it.
            return (DirectResultFor(FailedOutcome(ex)), new EmailResendResult(EmailLogOutcome.Failed, detail));
        }
    }

    private Task RecordListConfirmationAsync(
        string email, string? templateId, Dictionary<string, object> personalisation,
        EmailLogOutcome outcome, string? detail, string? messageId) =>
        emailLog.TryRecordAsync(
            new EmailLogRecord(
                EmailLogSource.Module, ListSignupConfirmationTemplateKey, email, ListSignupConfirmationSubject,
                templateId, EmailLogRecording.Snapshot(personalisation), ListSignupClientReference,
                UnsubscribeUrl: null, outcome, detail, messageId),
            logger);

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
        var channel = await runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, cancellationToken);
        return await SendGenericTemplateAsync(
            channel, email, subject, body, unsubscribeUrl, clientReference, cancellationToken);
    }

    // The same send, for a caller that found the channel itself. The page follow welcome does, so
    // that a failure to find it counts as a failure before the send.
    private async Task<NotifySendOutcome> SendGenericTemplateAsync(
        NotifyChannel channel, string email, string subject, string body, string? unsubscribeUrl,
        string? clientReference, CancellationToken cancellationToken)
    {
        var personalisation = new Dictionary<string, object>
        {
            // Notify shows a subject as plain text, so it is only flattened: one line, no control
            // characters. Escaping it would put literal backslashes in the inbox.
            ["subject"] = NotifyMarkdownEscaper.Flatten(subject),
            ["body"] = body
        };
        var absoluteUnsubscribeUrl = string.IsNullOrWhiteSpace(unsubscribeUrl) ? null : Absolute(unsubscribeUrl);

        Task Record(EmailLogOutcome outcome, string? detail, string? messageId) =>
            emailLog.TryRecordAsync(
                new EmailLogRecord(
                    EmailLogSource.Module, GenericTemplateKey, email, subject, channel.TemplateId,
                    EmailLogRecording.Snapshot(personalisation), clientReference, absoluteUnsubscribeUrl,
                    outcome, detail, messageId),
                logger);

        try
        {
            var response = await channel.Client.SendEmailAsync(
                email,
                channel.TemplateId ?? string.Empty,
                personalisation,
                clientReference: clientReference,
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                oneClickUnsubscribeUrl: absoluteUnsubscribeUrl,
                // Nothing. Notify's sanitiser escapes every Markdown character in a placeholder. In
                // the plain-text subject that shows as literal backslashes ("\[TEST\]"), and in
                // ((body)) it would flatten the administrator's headings and remove their links.
                // The body is escaped at the interpolation boundary instead, and the subject is
                // flattened above.
                sanitiseContentFor: null);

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
        catch (Exception ex)
        {
            var outcome = FailedOutcome(ex);
            // The exception is not passed to the logger: its message can hold the address. The type and a
            // masked message are enough to start an investigation.
            if (outcome.KeyRejected)
            {
                logger.LogError(
                    "GOV.UK Notify rejected the API key. {ExceptionType}: {Error}",
                    ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }
            else if (outcome.NotSent)
            {
                logger.LogError(
                    "GOV.UK Notify rejected a notification send. {ExceptionType}: {Error}",
                    ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }
            else
            {
                logger.LogError(
                    "Failed to send a notification email. {ExceptionType}: {Error}",
                    ex.GetType().Name, SendErrorText.Redact(ex.Message));
            }
            await Record(EmailLogOutcome.Failed, EmailLogRecording.FailureDetail(ex), messageId: null);
            return outcome;
        }
    }

    // The one reading of a failed GOV.UK Notify call. Every send path uses it, so a refusal is
    // permanent or worth another go in the same way everywhere.
    //  - A Notify answer with a 4xx status, except 429, fails the same way every time (400 bad
    //    request, 403 key refused, any other client error), so it is permanent. Any 4xx, 429 too,
    //    means Notify did not take the email. Only a 403 is a rejected key.
    //  - A key the SDK cannot sign with fails the same way until it is entered again, so it is
    //    permanent and a rejected key.
    //  - A 5xx, a message with no status code, a timeout or a network error is worth another go,
    //    and can come after Notify took the email.
    // The status code is read from the start of the SDK's message only.
    private static NotifySendOutcome FailedOutcome(Exception ex)
    {
        if (ex is global::Notify.Exceptions.NotifyClientException)
        {
            var message = ex.Message ?? string.Empty;
            var code = EmailLogRecording.StatusCodeOf(message);
            return new NotifySendOutcome
            {
                Succeeded = false, Error = message, Retryable = code is not (>= 400 and < 500 and not 429),
                NotSent = code is >= 400 and < 500, KeyRejected = code is 403
            };
        }

        if (NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex))
        {
            return new NotifySendOutcome
            {
                Succeeded = false, Error = EmailLogRecording.RejectedKeyDetail, Retryable = false, NotSent = true,
                KeyRejected = true
            };
        }

        return new NotifySendOutcome { Succeeded = false, Error = EmailLogRecording.FailureDetail(ex), Retryable = true };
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
        logger.LogWarning(
            "GOV.UK Notify sanitised {Fields} on an outgoing notification; the interpolation escaper " +
            "let something through.",
            string.Join(", ", response.SanitisedContent.Keys.OrderBy(k => k, StringComparer.Ordinal)));
    }

    // A url that is already absolute is left alone: a resend from the email log passes back the
    // stored one, which the first send already prefixed.
    private string Absolute(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            return path;
        }

        var baseUrl = _settings.LinkBaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl)) return path;
        return $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
    }

    // Blank reply-to configuration must reach Notify as null, not "" — an empty string is not a
    // valid emailReplyToId and Notify's own default reply-to only applies when the argument is null.
    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
