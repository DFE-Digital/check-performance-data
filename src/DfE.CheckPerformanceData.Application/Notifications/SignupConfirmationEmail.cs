namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which confirmation email a sign-up needs.</summary>
public enum SignupConfirmationKind
{
    /// <summary>A link that joins a mailing list.</summary>
    List,

    /// <summary>A link that follows a content page.</summary>
    Page
}

/// <summary>
/// One confirmation email that waits on <see cref="ISignupConfirmationQueue"/>. It holds plain data
/// only, so a background sender can send it after the request has ended.
///
/// A class, not a record: a record prints every property in <c>ToString</c>, and this one holds an
/// email address. Log <see cref="Target"/>, never the item.
/// </summary>
public sealed class SignupConfirmationEmail
{
    public required SignupConfirmationKind Kind { get; init; }

    /// <summary>The normalised address to send to.</summary>
    public required string Email { get; init; }

    /// <summary>The list name or the page title that the email names.</summary>
    public required string Title { get; init; }

    /// <summary>The confirmation link, relative to the site root. It holds the raw token.</summary>
    public required string ConfirmUrl { get; init; }

    /// <summary>
    /// The lookup hash of the confirm token in <see cref="ConfirmUrl"/>. The sender asks
    /// <see cref="ISignupConfirmationGate"/> with it whether the link still works.
    /// </summary>
    public required string TokenHash { get; init; }

    /// <summary>The list or page, for logs. It holds no address.</summary>
    public required string Target { get; init; }

    public override string ToString() => $"{Kind} confirmation for {Target}";
}

/// <summary>
/// Takes a sign-up confirmation email off the request. The open sign-up form must take the same
/// time for an address the service knows and for a new one. A known address gets no email, so the
/// request must not wait for GOV.UK Notify for a new one either.
/// </summary>
public interface ISignupConfirmationQueue
{
    /// <summary>
    /// Queues the email and returns at once. Never waits on the queue or on Notify. False means the
    /// email was not queued (the queue is full or closed); the caller logs that and carries on.
    /// </summary>
    bool TryEnqueue(SignupConfirmationEmail email);
}

/// <summary>
/// Decides at send time whether a queued confirmation is still wanted. An email can wait in the
/// queue while an admin erases the address, or the link is revoked or used.
/// </summary>
public interface ISignupConfirmationGate
{
    /// <summary>
    /// True only when the confirm token still works (it exists, and is unused, not revoked and not
    /// expired) and the address is not suppressed.
    /// </summary>
    Task<bool> IsStillWantedAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);

    /// <summary>
    /// Records that the email went, on its confirm token. A repeat request then keeps this link and
    /// sends nothing.
    /// </summary>
    Task RecordSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);

    /// <summary>
    /// Records on the confirm token that its send failed or threw. A repeat request then sends a
    /// fresh link. The link keeps working: a send that timed out can still have reached the inbox,
    /// and an admin can resend the email from the log.
    /// </summary>
    Task RecordNotSentAsync(SignupConfirmationEmail email, CancellationToken cancellationToken);
}
