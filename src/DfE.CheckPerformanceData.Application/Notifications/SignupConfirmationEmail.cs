namespace DfE.CheckPerformanceData.Application.Notifications;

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
