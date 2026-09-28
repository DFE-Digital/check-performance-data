using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DfE.CheckPerformanceData.Application.Notify;

public interface INotifyEmailClient
{
    /// <summary>
    /// Sends one email through GOV.UK Notify.
    /// </summary>
    /// <param name="email">Recipient address.</param>
    /// <param name="templateId">Notify template id.</param>
    /// <param name="personalisation">Values for the template's placeholders.</param>
    /// <param name="clientReference">
    /// Our own identifier for this message, echoed back on the response and usable as a filter when
    /// polling delivery statuses — which is what lets one call cover a whole send rather than one
    /// call per recipient.
    /// </param>
    /// <param name="emailReplyToId">A reply-to address configured on the Notify service.</param>
    /// <param name="oneClickUnsubscribeUrl">
    /// Our unsubscribe endpoint, placed in the message's <c>List-Unsubscribe</c> header so mail
    /// clients show a one-click unsubscribe control (RFC 8058). Must be an endpoint that actions the
    /// unsubscribe by itself: Notify's own template checkbox only records the request on a report
    /// that a human has to download and apply.
    /// </param>
    /// <param name="sanitiseContentFor">
    /// Placeholder keys whose values Notify should strip Markdown and URLs from before rendering.
    /// Only for values we did not author — never for a body we deliberately wrote as Markdown, which
    /// it would flatten.
    /// </param>
    Task<NotifySendResult> SendEmailAsync(
        string email,
        string templateId,
        Dictionary<string, object>? personalisation = null,
        string? clientReference = null,
        string? emailReplyToId = null,
        string? oneClickUnsubscribeUrl = null,
        IReadOnlyList<string>? sanitiseContentFor = null);

    /// <summary>
    /// Asks GOV.UK Notify to render a template with the given personalisation, without sending
    /// anything. What the email-template admin area's preview pane uses so an administrator sees
    /// the same rendering Notify would actually produce.
    /// </summary>
    Task<NotifyPreviewResult> GeneratePreviewAsync(
        string templateId, Dictionary<string, object> personalisation);

    /// <summary>
    /// One cheap, read-only call that proves the API key and, when a template id is given, the
    /// template too — never sends anything. With a template id it fetches the template and checks
    /// its type and placeholder shape; with none it falls back to listing notifications, which
    /// proves only the key.
    /// </summary>
    Task<NotifyVerifyOutcome> VerifyKeyAsync(string? templateId, CancellationToken cancellationToken = default);
}

/// <summary>What one key/template verification found.</summary>
public enum NotifyVerifyOutcome
{
    /// <summary>The key was accepted and the template exists with the right shape.</summary>
    Works,

    /// <summary>The key was accepted; no template id was given to check.</summary>
    WorksNoTemplate,

    /// <summary>GOV.UK Notify rejected the key (a 403 or an auth error).</summary>
    KeyRejected,

    /// <summary>The template id does not exist for this key's service.</summary>
    TemplateNotFound,

    /// <summary>The template exists but isn't an email template with a ((subject)) and a ((body)).</summary>
    TemplateWrongShape,

    /// <summary>Anything else — a network failure, a 5xx, or an unrecognised error.</summary>
    Unreachable
}
