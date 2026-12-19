namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Mailing-list signup and page following for somebody who is not signed in.
///
/// The caller first asks <see cref="IOpenSignupSourceCheck"/>: only a published Email sign-up
/// widget with "Only people signed in" unticked opens a list or a page this way. These are the
/// only unauthenticated requests in the service that cause outbound mail, which is what the double
/// opt-in and the rate limits are for. A page follow and a list sign-up share the rate limits, so
/// one inbox gets no more mail from both than from one.
/// </summary>
public interface IOpenSignupService
{
    /// <summary>
    /// Starts a signup. Creates an unconfirmed subscriber if the address is new, mints a
    /// single-use confirmation token and queues its email on <see cref="ISignupConfirmationQueue"/>.
    /// It does not wait for the send. Nothing joins the list until that link is clicked, so an
    /// address typed by somebody else never receives list mail. <paramref name="sourcePageNodeId"/> is
    /// the page the form was on. It rides on the confirmation link and is stored on the membership
    /// when the link is used. The caller must have checked that the page offers the list.
    /// </summary>
    Task<OpenSignupOutcome> RequestAsync(
        string email, string listKey, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default, Guid? sourcePageNodeId = null);

    /// <summary>
    /// Starts a page follow. The same as <see cref="RequestAsync"/>, but the confirmation email names
    /// the page, and the link follows the page instead of joining a list. Names are kept only when
    /// <see cref="OpenPageFollowSource.AskName"/> is true, and they are optional.
    /// </summary>
    Task<OpenSignupOutcome> RequestPageFollowAsync(
        string email, OpenPageFollowSource page, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a confirmation link for display, without changing anything. Null for a token that
    /// is unknown, expired, revoked, already used or scoped to something else — the caller renders
    /// one page for all of them, so a guess cannot be told apart from a genuine expired link.
    /// </summary>
    Task<ConfirmSignupPreview?> PreviewConfirmAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes a signup or a page follow with the names as submitted on the confirmation page — which may differ
    /// from whatever was parked on the token, because the page lets the owner edit or clear them
    /// before anything is stored. Single-use: a token already spent resolves to <see cref="ConfirmSignupResult.LinkInvalid"/>.
    /// </summary>
    Task<ConfirmSignupOutcome> ConfirmAsync(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken = default);
}
