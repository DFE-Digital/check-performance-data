using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.Notify;
using Notify.Client;
using Notify.Interfaces;
using Notify.Models.Responses;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The one place this service talks to the GOV.UK Notify SDK. Depends on the SDK's
// IAsyncNotificationClient rather than the concrete NotificationClient so the forwarding and the
// response mapping are testable without an HTTP round trip.
public sealed class NotifyEmailClient : INotifyEmailClient
{
    private readonly IAsyncNotificationClient _inner;

    public NotifyEmailClient(IAsyncNotificationClient inner)
    {
        _inner = inner;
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
        var response = await _inner.SendEmailAsync(
            email,
            templateId,
            personalisation: personalisation,
            clientReference: clientReference,
            emailReplyToId: emailReplyToId,
            oneClickUnsubscribeURL: oneClickUnsubscribeUrl,
            // The SDK wants a List<string>; null must stay null rather than becoming an empty list,
            // which would put an empty sanitise_content_for on the wire.
            sanitiseContentFor: sanitiseContentFor?.ToList());

        return ToSendResult(response);
    }

    public async Task<NotifyPreviewResult> GeneratePreviewAsync(
        string templateId, Dictionary<string, object> personalisation)
    {
        // The SDK's own TemplatePreviewResponse model does not carry the response's "html" field
        // on this SDK version, even though GOV.UK Notify's API returns one. Reading the raw
        // response through the SDK's public BaseClient.POST, rather than through
        // GenerateTemplatePreviewAsync, is what makes it available. _inner is only ever the
        // concrete SDK client in production; a test double falls back to the SDK's own model,
        // where Html stays null.
        if (_inner is BaseClient baseClient)
        {
            var body = JsonSerializer.Serialize(new { personalisation });
            var raw = await baseClient.POST($"v2/template/{templateId}/preview", body);
            return NotifyPreviewJson.Parse(raw);
        }

        var response = await _inner.GenerateTemplatePreviewAsync(templateId, personalisation);
        return new NotifyPreviewResult { Subject = response.subject, Body = response.body, Html = null };
    }

    // The SDK's response exposes public fields with no null guards, and its own Equals override
    // dereferences content unconditionally. The email has already been accepted by the time we get
    // here, so a thin response must map to nulls rather than throw and make a successful send look
    // like a failure.
    public static NotifySendResult ToSendResult(EmailNotificationResponse response) =>
        new()
        {
            Id = response.id,
            Reference = response.reference,
            RenderedSubject = response.content?.subject,
            RenderedBody = response.content?.body,
            SanitisedContent = response.sanitisedContent?.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, string>)pair.Value)
        };
}
