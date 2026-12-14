namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Result of an open signup request. Deliberately coarse: the caller renders the same page for
/// every outcome except a rate-limited one, so the response cannot be used to work out whether an
/// address is already on a list.
/// </summary>
public enum OpenSignupOutcome
{
    /// <summary>
    /// The request was accepted. Says nothing about whether an email was sent — it is not sent for
    /// an address already confirmed on the list, and the caller must not be able to tell.
    /// </summary>
    Accepted,

    /// <summary>The list does not exist or is closed.</summary>
    NoSuchList,

    /// <summary>The address is not a plausible email address.</summary>
    InvalidAddress,

    /// <summary>
    /// The list requires a name and one was missing, or a typed name failed
    /// <see cref="SubscriberNameRules"/>. Checked before any address- or rate-limit-based outcome,
    /// so it depends only on what was typed, never on whether the address is already known.
    /// </summary>
    InvalidName,

    /// <summary>Too many attempts. The only outcome the caller is told apart from acceptance.</summary>
    RateLimited
}

/// <summary>
/// What a confirmation link resolves to before anything is written — enough to render an editable
/// page, and nothing else. Looking this up never marks the token used. For a page follow,
/// <see cref="PageNodeId"/> is set, <see cref="ListKey"/> is empty and <see cref="ListName"/> is the
/// page title.
/// </summary>
public sealed record ConfirmSignupPreview(
    string ListKey, string ListName, NameCollection NameCollection,
    string? FirstName, string? LastName, Guid? PageNodeId = null);

/// <summary>The page that a confirmed page follow is for. <see cref="Path"/> has no leading slash.</summary>
public sealed record ConfirmedPage(Guid Id, string Title, string Path);

/// <summary>Whether a confirm POST succeeded, and why not when it did not.</summary>
public enum ConfirmSignupResult
{
    /// <summary>The address is confirmed and the list joined, with whichever names were submitted.</summary>
    Confirmed,

    /// <summary>The token is unknown, expired, revoked, already used, or scoped to something else.</summary>
    LinkInvalid,

    /// <summary>The token is still live, but a submitted name failed <see cref="SubscriberNameRules"/>.</summary>
    InvalidName
}

/// <summary>Result of a confirm POST.</summary>
public sealed record ConfirmSignupOutcome(
    ConfirmSignupResult Result, MailingListDto? List, IReadOnlyList<NameFieldError> NameErrors)
{
    /// <summary>Set instead of <see cref="List"/> when the confirmed link was for a page follow.</summary>
    public ConfirmedPage? Page { get; init; }

    /// <summary>
    /// A new <see cref="SubscriberTokenScope.ManagePreferences"/> token for a subscriber with no DfE
    /// Sign-in account, so the confirmed page can link to their preferences. Null for a signed-in
    /// subscriber, who uses the signed-in settings page.
    /// </summary>
    public string? ManageToken { get; init; }

    public static readonly ConfirmSignupOutcome Invalid = new(ConfirmSignupResult.LinkInvalid, null, []);
}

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
