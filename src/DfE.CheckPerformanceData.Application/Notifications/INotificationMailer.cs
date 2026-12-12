using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends the module's own emails. Separate from <c>INotifyService</c>, which carries the six
/// transactional journey emails and has a personalisation contract shaped around change requests.
/// </summary>
public interface INotificationMailer
{
    /// <summary>
    /// Sends the double-opt-in link for an open mailing-list signup. Failure is reported rather
    /// than thrown: the subscriber row and the token are already written, so the person can be
    /// re-sent a link, and a Notify outage must not surface as an error page on a public form.
    /// </summary>
    /// <summary>
    /// <paramref name="names"/> feeds the {{FirstName}}/{{LastName}} placeholders when the
    /// published template offers them. An anonymous open-signup request always passes
    /// <see cref="SubscriberNames.None"/> here — a stranger's typed name must never reach the
    /// inbox it names before the owner has confirmed anything — so the placeholders render only
    /// their author-chosen fallback until a future caller has a proven name to offer.
    /// </summary>
    Task<bool> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, SubscriberNames? names = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the double-opt-in link for following a page without signing in. Only the published
    /// "Page follow confirmation" template is used; there is no interim GOV.UK Notify template.
    /// Returns false, and records the email as not sent, when nothing is published. Failure is
    /// reported, not thrown, for the same reason as <see cref="SendListConfirmationAsync"/>.
    /// </summary>
    Task<bool> SendPageFollowConfirmationAsync(
        string email, string pageTitle, string confirmUrl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells a signed-in person that they now follow a page, from the published "Page follow
    /// welcome" template. <paramref name="pagePath"/> and <paramref name="unsubscribePath"/> are
    /// made absolute against the configured link base. Returns false, and sends nothing, when no
    /// template is published or it has a link that is not allowed. Never throws for a Notify outage.
    /// </summary>
    Task<bool> SendPageFollowWelcomeAsync(
        string email, string pageTitle, string pagePath, string unsubscribePath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends words already rendered from an administrator-authored template. Returns Notify's own
    /// message id on success, which is the join key for reconciling delivery status later, and null
    /// on failure — the outbox decides whether that failure is worth retrying.
    /// </summary>
    /// <param name="unsubscribeUrl">
    /// Placed in the List-Unsubscribe header so mail clients show the one-click control. Required
    /// for anything a person subscribed to: Notify's terms make honouring unsubscribes the sender's
    /// responsibility, and their own template checkbox only records the request on a report.
    /// </param>
    Task<NotifySendOutcome> SendRenderedAsync(
        string email,
        string subject,
        string body,
        string? unsubscribeUrl,
        string? clientReference,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a mailing-list confirmation again from the values the email log stored for it, through
    /// the interim Notify template configured now. Recorded as a new row like any other send.
    /// </summary>
    Task<EmailResendResult> ResendListConfirmationAsync(
        string email,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a page follow confirmation again, rendered from the page title and confirm link the
    /// email log stored, through the template published now. Recorded as a new row like any other send.
    /// </summary>
    Task<EmailResendResult> ResendPageFollowConfirmationAsync(
        string email,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a page follow welcome again, from the page title, page link and unsubscribe link the email
    /// log stored, through the template published now. Recorded as a new row like any other send.
    /// </summary>
    Task<EmailResendResult> ResendPageFollowWelcomeAsync(
        string email,
        IReadOnlyDictionary<string, string?> personalisation,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// What happened to one send. Distinguishes "try again later" from "this will fail identically
/// every time", which is the distinction the outbox needs and the existing Polly pipeline does not
/// make.
/// </summary>
public sealed record NotifySendOutcome
{
    public required bool Succeeded { get; init; }

    /// <summary>Notify's message id, on success.</summary>
    public string? MessageId { get; init; }

    public string? Error { get; init; }

    /// <summary>
    /// False for a 4xx: a malformed request fails the same way however many times it is retried,
    /// so retrying it only delays the moment somebody notices.
    /// </summary>
    public bool Retryable { get; init; }

    /// <summary>True only when Notify answered with a 4xx rejection, so the email certainly did not
    /// go out. False for a 5xx, a timeout or a network error, where it may have.</summary>
    public bool NotSent { get; init; }

    /// <summary>True when Notify refused the API key: a 403, or an auth failure before the call.
    /// No email can go out until somebody fixes the key, so the outbox holds every row rather
    /// than failing this one.</summary>
    public bool KeyRejected { get; init; }

    /// <summary>True when this send was logged by the console fake rather than sent for real —
    /// carried alongside <see cref="Succeeded"/> so a mocked send is never mistaken for a live
    /// delivery by anything reading the outcome.</summary>
    public bool Mocked { get; init; }

    /// <summary>Set alongside <see cref="Mocked"/>: which reason the current mode gives for not
    /// sending for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}
