using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The module's own outbound mail. Goes through INotifyEmailClient, the same chokepoint the
// transactional journey emails use, but with its own templates and its own failure contract:
// nothing here throws, because every caller is a public form or a background job for which a Notify
// outage must not become an error page or a lost row.
public sealed class NotificationMailer : INotificationMailer
{
    private readonly INotifyEmailClient _client;
    private readonly NotifySettings _settings;
    private readonly INotifyIdentity _identity;
    private readonly ILogger<NotificationMailer> _logger;

    public NotificationMailer(
        INotifyEmailClient client,
        IOptions<NotifySettings> settings,
        INotifyIdentity identity,
        ILogger<NotificationMailer> logger)
    {
        _client = client;
        _settings = settings.Value;
        _identity = identity;
        _logger = logger;
    }

    public async Task<bool> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, CancellationToken cancellationToken = default)
    {
        var templateId = _settings.ListSignupConfirmTemplateId;

        // The "no template configured" guard only applies to the real service: the fake never talks
        // to Notify, so a blank id is passed through untouched and the fake ignores it.
        if (!_identity.IsFake && string.IsNullOrWhiteSpace(templateId))
        {
            // One warning naming the setting, not one per recipient. An unconfigured template in a
            // new environment is a deployment gap, and the signup still succeeds — the row and the
            // token exist, so a link can be re-sent once the template is set.
            _logger.LogWarning(
                "No GOV.UK Notify template is configured for mailing-list confirmations; no email " +
                "was sent. Set Notify:ListSignupConfirmTemplateId.");
            return false;
        }

        try
        {
            await _client.SendEmailAsync(
                email,
                templateId ?? string.Empty,
                new Dictionary<string, object>
                {
                    ["list name"] = listName,
                    ["confirm url"] = Absolute(confirmUrl)
                },
                // Named so a confirmation can be told from a notification when reconciling delivery
                // statuses, without carrying anything about who it went to.
                clientReference: "list-signup-confirmation",
                emailReplyToId: NullIfBlank(_settings.ReplyToId),
                // The list name and the URL are ours, not user input, so there is nothing here to
                // sanitise — and sanitising the URL would strip the link we are asking them to click.
                sanitiseContentFor: null);

            return true;
        }
        catch (Exception ex)
        {
            // Address deliberately absent from the log line.
            _logger.LogError(ex, "Failed to send a mailing-list confirmation email.");
            return false;
        }
    }

    public async Task<NotifySendOutcome> SendRenderedAsync(
        string email,
        string subject,
        string body,
        string? unsubscribeUrl,
        string? clientReference,
        CancellationToken cancellationToken = default)
    {
        var templateId = _settings.GenericEmailTemplateId;

        // Same fake exemption as above: on the fake, a blank template id is passed through rather
        // than treated as a configuration gap.
        if (!_identity.IsFake && string.IsNullOrWhiteSpace(templateId))
        {
            _logger.LogWarning(
                "No generic GOV.UK Notify template is configured, so no administrator-authored " +
                "email can be sent. Set Notify:GenericEmailTemplateId.");
            // Not retryable: this is a configuration gap, and retrying it fills the outbox with
            // rows that will fail identically until somebody sets the value.
            return new NotifySendOutcome { Succeeded = false, Error = "No generic template configured", Retryable = false };
        }

        try
        {
            var response = await _client.SendEmailAsync(
                email,
                templateId ?? string.Empty,
                new Dictionary<string, object>
                {
                    ["subject"] = subject,
                    ["body"] = body
                },
                clientReference: clientReference,
                emailReplyToId: NullIfBlank(_settings.ReplyToId),
                oneClickUnsubscribeUrl: string.IsNullOrWhiteSpace(unsubscribeUrl)
                    ? null
                    : Absolute(unsubscribeUrl),
                // Only the subject. Notify's sanitiser escapes every Markdown character in the named
                // placeholder and strips URLs from it — right for a subject line, and catastrophic
                // for ((body)), where it would flatten the administrator's headings and remove the
                // links they deliberately wrote, the unsubscribe link included. The body is escaped
                // at the interpolation boundary instead, and what Notify reports changing here acts
                // as a free canary on that escaper.
                sanitiseContentFor: ["subject"]);

            if (response.SanitisedContent is { Count: > 0 })
            {
                // Notify altered something we thought was safe. Worth knowing even though the send
                // succeeded — it means content reached it that it judged unsafe.
                _logger.LogWarning(
                    "GOV.UK Notify sanitised {FieldCount} field(s) on an outgoing notification.",
                    response.SanitisedContent.Count);
            }

            return new NotifySendOutcome { Succeeded = true, MessageId = response.Id };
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
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send a notification email.");
            return new NotifySendOutcome { Succeeded = false, Error = ex.Message, Retryable = true };
        }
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
