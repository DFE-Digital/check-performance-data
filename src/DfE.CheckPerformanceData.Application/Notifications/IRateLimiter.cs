namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// A fixed-window counter keyed by an arbitrary string — a window opens at the first attempt
/// against a key and resets once it has elapsed, rather than continuously sliding.
///
/// Deliberately not ASP.NET Core's rate-limiting middleware: the limits here are per email address
/// and per administrator, which are values known only after the request body has been bound and
/// the caller identified. Middleware runs too early to see either.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Records an attempt against <paramref name="key"/> and reports the outcome, including the
    /// count reached and when the window resets. Keeps counting past the limit deliberately, so a
    /// caller who keeps hammering does not slide back under it early.
    /// </summary>
    Task<RateLimitDecision> AcquireAsync(
        string key, int limit, TimeSpan window, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an attempt against <paramref name="key"/> and reports whether it is within the limit.
    /// A thin wrapper over <see cref="AcquireAsync"/> for callers that have nothing to tell an
    /// operator about when the window resets.
    /// </summary>
    Task<bool> TryAcquireAsync(
        string key, int limit, TimeSpan window, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives back the one attempt that <paramref name="acquired"/> recorded against
    /// <paramref name="key"/>. A caller that checks several limits in turn uses it for the limits
    /// that passed when a later one refuses, so a refused request spends nothing. It takes nothing
    /// when the window has rolled since the attempt, and never makes the count less than zero.
    /// </summary>
    Task RefundAsync(string key, RateLimitDecision acquired, CancellationToken cancellationToken = default);

    /// <summary>Removes any counter held against <paramref name="key"/>. Used by erasure, so a
    /// forgotten address starts with a clean signup allowance rather than inheriting whatever an
    /// earlier attempt (by the same person, or someone else who once tried this address) left
    /// behind.</summary>
    Task ForgetAsync(string key, CancellationToken cancellationToken = default);
}
