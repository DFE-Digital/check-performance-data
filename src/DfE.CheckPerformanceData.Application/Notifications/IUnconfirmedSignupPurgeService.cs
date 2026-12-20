namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Deletes sign-ups that nobody confirmed. A person who is not signed in asks for a mailing list
/// or a page follow, and nothing starts until they click the link we email. If they never do, the
/// request is deleted once it is older than the cutoff.
/// </summary>
public interface IUnconfirmedSignupPurgeService
{
    /// <summary>
    /// Deletes every anonymous, unconfirmed, unsuppressed subscriber with no list or page
    /// membership whose last request is older than <paramref name="cutoffUtc"/>, with its tokens
    /// and the confirmation emails logged for its address. Also deletes unused confirmation
    /// tokens (and the names parked on them) older than the cutoff for anonymous subscribers who
    /// did confirm something else. Confirmed, signed-in and suppressed subscribers are kept.
    /// </summary>
    Task<UnconfirmedSignupPurgeResult> PurgeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);
}
