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

    /// <summary>
    /// The list does not exist, is closed, or is not open to the address form from the page given.
    /// </summary>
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
