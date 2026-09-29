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
    private readonly ILogger<NotificationMailer> _logger;

    public NotificationMailer(
        INotifyRuntime runtime,
        IOptions<NotifySettings> settings,
        IEmailTemplateService templates,
        ILogger<NotificationMailer> logger)
    {
        _runtime = runtime;
        _settings = settings.Value;
        _templates = templates;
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

        if (rendered is not null)
        {
            if (!rendered.IsSendable)
            {
                _logger.LogWarning(
                    "The published mailing-list confirmation template rejected a link ({RejectedLinks}); " +
                    "no email was sent.", string.Join(", ", rendered.RejectedLinks));
                return false;
            }

            var outcome = await SendGenericTemplateAsync(
                email, rendered.Subject, rendered.Body, unsubscribeUrl: null,
                clientReference: "list-signup-confirmation", cancellationToken);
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
            return false;
        }

        try
        {
            await channel.Client.SendEmailAsync(
                email,
                templateId,
                new Dictionary<string, object>
                {
                    ["list name"] = listName,
                    ["confirm url"] = Absolute(confirmUrl)
                },
                clientReference: "list-signup-confirmation",
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                sanitiseContentFor: null);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a mailing-list confirmation email.");
            return false;
        }
    }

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

        try
        {
            var response = await channel.Client.SendEmailAsync(
                email,
                channel.TemplateId ?? string.Empty,
                new Dictionary<string, object>
                {
                    ["subject"] = subject,
                    ["body"] = body
                },
                clientReference: clientReference,
                emailReplyToId: NullIfBlank(channel.ReplyToId),
                oneClickUnsubscribeUrl: string.IsNullOrWhiteSpace(unsubscribeUrl) ? null : Absolute(unsubscribeUrl),
                // Only the subject. Notify's sanitiser escapes every Markdown character in the named
                // placeholder and strips URLs from it — right for a subject line, and catastrophic
                // for ((body)), where it would flatten the administrator's headings and remove the
                // links they deliberately wrote, the unsubscribe link included. The body is escaped
                // at the interpolation boundary instead, and what Notify reports changing here acts
                // as a free canary on that escaper.
                sanitiseContentFor: ["subject"]);

            WarnIfSanitised(response);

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
            return new NotifySendOutcome { Succeeded = false, Error = message, Retryable = !permanent };
        }
        // A rejected key fails identically on every retry until it's re-entered, so this is
        // permanent rather than falling through to the generic, retryable case below.
        catch (Exception ex) when (NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex))
        {
            _logger.LogError(ex, "GOV.UK Notify rejected the API key.");
            return new NotifySendOutcome
            {
                Succeeded = false, Error = "GOV.UK Notify rejected the API key.", Retryable = false
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a notification email.");
            return new NotifySendOutcome { Succeeded = false, Error = ex.Message, Retryable = true };
        }
    }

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
