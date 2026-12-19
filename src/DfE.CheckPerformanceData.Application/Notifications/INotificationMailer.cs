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
    Task<DirectSendResult> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, SubscriberNames? names = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the double-opt-in link for following a page without signing in. Only the published
    /// "Page follow confirmation" template is used; there is no interim GOV.UK Notify template.
    /// Returns <see cref="DirectSendResult.NotSent"/>, and records the email as not sent, when
    /// nothing is published. Failure is reported, not thrown, for the same reason as
    /// <see cref="SendListConfirmationAsync"/>.
    /// </summary>
    Task<DirectSendResult> SendPageFollowConfirmationAsync(
        string email, string pageTitle, string confirmUrl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells a signed-in person that they now follow a page, from the published "Page follow
    /// welcome" template. <paramref name="pagePath"/> and <paramref name="unsubscribePath"/> are
    /// made absolute against the configured link base. Returns <see cref="DirectSendResult.NotSent"/>,
    /// and sends nothing, when no template is published, it has a link that is not allowed, it
    /// cannot be rendered, or the Notify channel cannot be found. Those failures come before the
    /// Notify call, so the email certainly did not go. Never throws for a Notify outage: a failed
    /// call is NotSent or MayHaveGone.
    /// </summary>
    Task<DirectSendResult> SendPageFollowWelcomeAsync(
        string email, string pageTitle, string pagePath, string unsubscribePath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records, without sending, that a page follow welcome was due and was skipped for
    /// <paramref name="reason"/>. The row is "not sent" with the same sentence a mocked send gives.
    /// The caller mints no link: the row holds a masked unsubscribe link, which the email log
    /// replaces with a fresh one on a resend. Never throws.
    /// </summary>
    Task LogPageFollowWelcomeNotSentAsync(
        string email, string pageTitle, string pagePath, NotifyMockReason reason,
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
