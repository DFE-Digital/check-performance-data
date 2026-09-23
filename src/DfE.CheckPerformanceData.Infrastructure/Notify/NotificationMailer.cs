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
    private readonly ILogger<NotificationMailer> _logger;

    public NotificationMailer(
        INotifyEmailClient client,
        IOptions<NotifySettings> settings,
        ILogger<NotificationMailer> logger)
    {
        _client = client;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<bool> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, CancellationToken cancellationToken = default)
    {
        var templateId = _settings.ListSignupConfirmTemplateId;

        if (string.IsNullOrWhiteSpace(templateId))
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
                templateId,
                new Dictionary<string, object>
                {
                    ["list name"] = listName,
                    ["confirm url"] = Absolute(confirmUrl)
                },
                // Named so a confirmation can be told from a notification when reconciling delivery
                // statuses, without carrying anything about who it went to.
                clientReference: "list-signup-confirmation",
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

    private string Absolute(string path)
    {
        var baseUrl = _settings.LinkBaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl)) return path;
        return $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
    }
}
