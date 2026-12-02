using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.Notify;
using Notify.Client;
using Notify.Interfaces;
using Notify.Models.Responses;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// The one place this service talks to the GOV.UK Notify SDK. Depends on the SDK's
// IAsyncNotificationClient rather than the concrete NotificationClient so the forwarding and the
// response mapping are testable without an HTTP round trip.
public sealed class NotifyEmailClient : INotifyEmailClient, INotifyDeliveryStatusClient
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

    public async Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
        string reference, string? olderThanId, CancellationToken cancellationToken = default)
    {
        // Not routed through the Polly pipeline that wraps SendEmailAsync's caller: that pipeline
        // retries 4xx responses, and a failed poll here is simply retried on the reconciler's next
        // tick rather than immediately.
        var list = await _inner.GetNotificationsAsync(
            templateType: "email", status: "", reference: reference,
            olderThanId: olderThanId ?? "", includeSpreadsheetUploads: false);

        var notifications = list.notifications;
        if (notifications is null) return new NotifyStatusPage([], false);

        var messages = notifications
            .Select(n => new NotifyMessageStatus(n.id, n.status, ParseCompletedAt(n.completedAt)))
            .ToList();

        // Driven by the link Notify actually returns, not by assuming every non-final page is
        // exactly 250 long — a shorter page that still carries a next link would otherwise be read
        // as final and never followed, leaving older messages unreachable.
        var hasMore = !string.IsNullOrEmpty(list.links?.next) && notifications.Count > 0;

        return new NotifyStatusPage(messages, hasMore);
    }

    public async Task<NotifyVerifyOutcome> VerifyKeyAsync(string? templateId, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(templateId))
            {
                // No template id to check: a cheap, read-only list call proves only the key.
                await _inner.GetNotificationsAsync(
                    templateType: "email", status: "", reference: "cpd-verify-key",
                    olderThanId: "", includeSpreadsheetUploads: false);
                return NotifyVerifyOutcome.WorksNoTemplate;
            }

            var template = await _inner.GetTemplateByIdAsync(templateId);
            var isEmail = string.Equals(template.type, "email", StringComparison.OrdinalIgnoreCase);
            var hasSubjectPlaceholder = template.subject?.Contains("((subject))", StringComparison.Ordinal) == true;
            var hasBodyPlaceholder = template.body?.Contains("((body))", StringComparison.Ordinal) == true;

            return isEmail && hasSubjectPlaceholder && hasBodyPlaceholder
                ? NotifyVerifyOutcome.Works
                : NotifyVerifyOutcome.TemplateWrongShape;
        }
        // A bare catch (NotifyAuthException) here would go unreached: every authenticated call on
        // this SDK version wraps the failure in an AggregateException instead (see
        // NotifyAuthExceptionUnwrapper), so both shapes are matched through the same filter.
        catch (Exception ex) when (NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex))
        {
            return NotifyVerifyOutcome.KeyRejected;
        }
        catch (global::Notify.Exceptions.NotifyClientException ex)
        {
            // The SDK does not surface the status code as a property (see NotificationMailer's
            // send-failure handling), so the message is the only signal available.
            var message = ex.Message ?? string.Empty;
            if (message.Contains("404", StringComparison.Ordinal) ||
                message.Contains("NoResultFound", StringComparison.OrdinalIgnoreCase))
            {
                return NotifyVerifyOutcome.TemplateNotFound;
            }

            if (message.Contains("403", StringComparison.Ordinal) ||
                message.Contains("AuthError", StringComparison.OrdinalIgnoreCase))
            {
                return NotifyVerifyOutcome.KeyRejected;
            }

            return NotifyVerifyOutcome.Unreachable;
        }
        catch (Exception)
        {
            // A network failure, a timeout, a 5xx — none of these say anything about the key or
            // the template, so they are all reported the same way: try again later.
            return NotifyVerifyOutcome.Unreachable;
        }
    }

    // Notify sends an ISO-8601 timestamp as a plain string; a value it cannot parse is treated as
    // unknown rather than thrown on, because the status itself is still worth recording.
    private static DateTime? ParseCompletedAt(string? completedAt)
    {
        if (string.IsNullOrWhiteSpace(completedAt)) return null;

        return DateTime.TryParse(
            completedAt, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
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

    public async Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
        string notifyId, CancellationToken cancellationToken = default)
    {
        try
        {
            var n = await _inner.GetNotificationByIdAsync(notifyId);
            return n is null ? null : new NotifyMessageStatus(n.id, n.status, ParseCompletedAt(n.completedAt));
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            // Notify keeps a message for seven days. Past that it answers 404, which is "no
            // record", not a fault.
            return null;
        }
    }

    // The SDK does not expose the status code, so the message text is the only signal. Authenticated
    // calls can wrap the failure in an AggregateException (see NotifyAuthExceptionUnwrapper).
    private static bool IsNotFound(Exception ex) => ex switch
    {
        global::Notify.Exceptions.NotifyClientException c =>
            c.Message.Contains("404", StringComparison.Ordinal) ||
            c.Message.Contains("NoResultFound", StringComparison.OrdinalIgnoreCase),
        AggregateException a => a.Flatten().InnerExceptions.Any(IsNotFound),
        _ => false
    };
}
