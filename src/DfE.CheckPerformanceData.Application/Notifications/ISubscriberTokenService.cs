namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Mints and redeems the opaque capabilities that go in an email's unsubscribe link.
///
/// The security shape mirrors the existing share tokens: 32 random bytes, base64url in the URL, only
/// the SHA-256 hash stored, and a constant-time comparison on redemption. A database read can never
/// reveal a live token.
/// </summary>
public interface ISubscriberTokenService
{
    /// <summary>
    /// Mints a token and returns the plaintext, which is the only time it exists outside an inbox.
    /// The token is stamped with <paramref name="emailNormalised"/> when given, which is the
    /// address the email is delivered to. Without it the subscriber's current address is used.
    /// A confirm link takes its expiry, names and source page in <paramref name="confirm"/>.
    /// </summary>
    Task<string> MintAsync(
        Guid subscriberId,
        SubscriberTokenScope scope,
        Guid? pageNodeId = null,
        Guid? mailingListId = null,
        string? emailNormalised = null,
        PendingConfirmDetails? confirm = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a token for the confirmation page without changing anything. Null for a token that
    /// is unknown, revoked or expired — the caller must render one identical page for all three, so
    /// a guess cannot be told apart from a genuine expired link.
    /// </summary>
    Task<UnsubscribeTarget?> DescribeAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Acts on a token. Returns false only when the token was never valid; a token that has already
    /// been used returns true, because a mail client is entitled to fire the request twice and the
    /// end state is the one that was asked for.
    /// </summary>
    Task<bool> RedeemAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes a token that was minted but never reached an inbox, so a send that failed or was
    /// skipped does not leave a live link behind. A token that is unknown is ignored.
    /// </summary>
    Task RevokeAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the earlier preferences links of a person after GOV.UK Notify accepts an email with a
    /// new one. Call it only after the email is accepted. It ends the preferences links that were
    /// made before the send was queued, and never a link in <paramref name="sentTokens"/>. A link
    /// made after the send was queued, such as the one on a confirmed sign-up page, stays live.
    /// When the send is gone, the sent link's own time is the limit. Sent tokens of other scopes
    /// end nothing.
    /// </summary>
    Task RevokeEarlierPreferencesLinksAsync(
        IReadOnlyCollection<string> sentTokens, Guid sendId, CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="RevokeEarlierPreferencesLinksAsync"/> for an email that no send queued, such as
    /// a resend from the email log. It ends the preferences links that were made before the
    /// oldest sent link, and never one in <paramref name="sentTokens"/>. A link made after the sent
    /// link stays live.
    /// </summary>
    Task RevokePreferencesLinksBeforeAsync(
        IReadOnlyCollection<string> sentTokens, CancellationToken cancellationToken = default);
}
