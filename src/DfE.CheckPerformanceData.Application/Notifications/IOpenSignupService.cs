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
/// page, and nothing else. Looking this up never marks the token used.
/// </summary>
public sealed record ConfirmSignupPreview(
    string ListKey, string ListName, NameCollection NameCollection,
    string? FirstName, string? LastName);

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
    public static readonly ConfirmSignupOutcome Invalid = new(ConfirmSignupResult.LinkInvalid, null, []);
}

/// <summary>
/// Mailing-list signup for somebody who is not signed in.
///
/// Page watching is not offered this way — see the schema trigger — but a mailing list is a
/// recruitment surface, so it can work for a visitor without a DfE Sign-in account. The caller
/// first asks <see cref="IOpenSignupSourceCheck"/>: only a published Email sign-up widget with
/// "Only people signed in" unticked opens a list this way. This is the only unauthenticated
/// endpoint in the service that causes outbound mail, which is what the double opt-in and the rate
/// limits are for.
/// </summary>
public interface IOpenSignupService
{
    /// <summary>
    /// Starts a signup. Creates an unconfirmed subscriber if the address is new, mints a
    /// single-use confirmation token and emails it. Nothing joins the list until that link is
    /// clicked, so an address typed by somebody else never receives list mail.
    /// </summary>
    Task<OpenSignupOutcome> RequestAsync(
        string email, string listKey, string clientKey, SubscriberNames? names = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a confirmation link for display, without changing anything. Null for a token that
    /// is unknown, expired, revoked, already used or scoped to something else — the caller renders
    /// one page for all of them, so a guess cannot be told apart from a genuine expired link.
    /// </summary>
    Task<ConfirmSignupPreview?> PreviewConfirmAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes a signup with the names as submitted on the confirmation page — which may differ
    /// from whatever was parked on the token, because the page lets the owner edit or clear them
    /// before anything is stored. Single-use: a token already spent resolves to <see cref="ConfirmSignupResult.LinkInvalid"/>.
    /// </summary>
    Task<ConfirmSignupOutcome> ConfirmAsync(
        string token, string? firstName, string? lastName, CancellationToken cancellationToken = default);
}
