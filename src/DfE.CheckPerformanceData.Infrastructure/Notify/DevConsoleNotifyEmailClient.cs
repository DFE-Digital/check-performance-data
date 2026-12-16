using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// The fake-path <see cref="INotifyEmailClient"/>. Never throws and never calls out — it exists so
/// every notification surface (subscribe, the outbox drain, the eventual test-send screen) can be
/// exercised with no GOV.UK Notify account at all. Logs enough that a developer can find and follow
/// a confirmation or unsubscribe link locally, while withholding the recipient's local part: this
/// fake is also the deployed default in development and review, where recipients are real staff.
/// </summary>
public sealed class DevConsoleNotifyEmailClient : INotifyEmailClient
{
    private readonly ILogger<DevConsoleNotifyEmailClient> _logger;
    private readonly IDevNotifyCapture? _capture;

    /// <param name="capture">The development capture, or null. NotifyRuntime gives it only while
    /// no real key is in use, on a host where <see cref="DevNotifyCapture.IsAllowed"/> is true.</param>
    public DevConsoleNotifyEmailClient(ILogger<DevConsoleNotifyEmailClient> logger, IDevNotifyCapture? capture = null)
    {
        _logger = logger;
        _capture = capture;
    }

    public async Task<NotifySendResult> SendEmailAsync(
        string email,
        string templateId,
        Dictionary<string, object>? personalisation = null,
        string? clientReference = null,
        string? emailReplyToId = null,
        string? oneClickUnsubscribeUrl = null,
        IReadOnlyList<string>? sanitiseContentFor = null)
    {
        var domain = DomainOnly(email);

        // Information-level summary only: recipient domain (never the local part), template
        // and reference ids, and whether a reply-to/unsubscribe link is present — safe for a
        // deployed environment's default log level. The personalisation values themselves
        // (confirmation tokens, unsubscribe URLs, rendered subject/body) go to Debug, below.
        _logger.LogInformation(
            "[Notify:Fake] Sending email\n  To: ***@{Domain}\n  Template: {TemplateId}\n  " +
            "Reference: {ClientReference}\n  ReplyTo: {ReplyToId}\n  " +
            "OneClickUnsubscribe: {HasUnsubscribeUrl}",
            domain,
            string.IsNullOrWhiteSpace(templateId) ? "(none)" : templateId,
            clientReference ?? "(none)",
            emailReplyToId ?? "(none)",
            !string.IsNullOrWhiteSpace(oneClickUnsubscribeUrl));

        // Everything a developer needs to follow a confirmation or unsubscribe link locally,
        // gated to Debug so it never ships at a deployed environment's default Information
        // level (see docs/technical/local-development/notify-configuration.md). The address and
        // the pupil names of a bulk confirmation are withheld even here.
        var personalisationText = personalisation is { Count: > 0 }
            ? string.Join(", ", personalisation.Select(kv =>
                NotifyService.KeysNoConsoleLogShows.Contains(kv.Key) ? $"{kv.Key}=(withheld)" : $"{kv.Key}={kv.Value}"))
            : "(none)";
        _logger.LogDebug(
            "[Notify:Fake] Personalisation for ***@{Domain}: {Personalisation}",
            domain,
            personalisationText);

        personalisation ??= new Dictionary<string, object>();
        personalisation.TryGetValue("subject", out var subjectValue);
        personalisation.TryGetValue("body", out var bodyValue);

        if (_capture is not null)
        {
            // A test aid only: a fault here must never fail the send.
            try
            {
                await _capture.RecordAsync(
                    email, templateId, personalisation, clientReference, oneClickUnsubscribeUrl, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Notify:Fake] The development capture did not keep an email for {Domain}.", domain);
            }
        }

        return new NotifySendResult
        {
            Id = Guid.NewGuid().ToString(),
            Reference = clientReference,
            RenderedSubject = subjectValue as string,
            RenderedBody = bodyValue as string,
            SanitisedContent = null,
            IsMocked = true
        };
    }

    public Task<NotifyPreviewResult> GeneratePreviewAsync(
        string templateId, Dictionary<string, object> personalisation)
    {
        personalisation.TryGetValue("subject", out var subject);
        personalisation.TryGetValue("body", out var body);

        _logger.LogDebug(
            "[Notify:Fake] Preview requested for template {TemplateId}; echoing subject/body with no HTML.",
            string.IsNullOrWhiteSpace(templateId) ? "(none)" : templateId);

        return Task.FromResult(new NotifyPreviewResult
        {
            Subject = subject as string,
            Body = body as string,
            Html = null
        });
    }

    public Task<NotifyVerifyOutcome> VerifyKeyAsync(string? templateId, CancellationToken cancellationToken = default)
    {
        // Never reached in practice — INotifyKeyVerifier checks the channel's IsMocked flag and
        // reports NoKey before ever calling this. Implemented harmlessly rather than throwing, so
        // nothing breaks if that check is ever skipped.
        _logger.LogDebug("[Notify:Fake] Verify requested with no real key configured.");
        return Task.FromResult(string.IsNullOrWhiteSpace(templateId)
            ? NotifyVerifyOutcome.WorksNoTemplate
            : NotifyVerifyOutcome.Works);
    }

    private static string DomainOnly(string email)
    {
        // A malformed address (no "@" at all, or one right at the end) must not fall back to a
        // real-looking domain — "***@example.org" reads exactly like a normal send and hides the
        // one thing worth noticing about it.
        var at = email.LastIndexOf('@');
        return at >= 0 && at < email.Length - 1 ? email[(at + 1)..] : "(no domain)";
    }
}
