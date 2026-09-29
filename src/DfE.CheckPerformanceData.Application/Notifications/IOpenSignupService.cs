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
/// Mailing-list signup for somebody who is not signed in.
///
/// Page watching is not offered this way — see the schema trigger — but a mailing list is a
/// recruitment surface, so it has to work for a visitor without a DfE Sign-in account. That makes
/// this the only unauthenticated endpoint in the service that causes outbound mail, which is what
/// the double opt-in and the rate limits are for.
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
    /// Completes a signup. Returns the list joined, or null when the token is unknown, expired,
    /// revoked or already used — all of which the caller renders identically.
    /// </summary>
    Task<MailingListDto?> ConfirmAsync(string token, CancellationToken cancellationToken = default);
}
