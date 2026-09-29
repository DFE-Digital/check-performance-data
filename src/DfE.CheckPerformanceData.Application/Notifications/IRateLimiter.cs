namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What one rate-limit attempt found: whether it was allowed, the count it reached, and the window
/// it was counted against. <see cref="ResetsAtUtc"/> is what lets a refused caller be told exactly
/// when to try again, instead of just "not now".
/// </summary>
public sealed record RateLimitDecision(bool Allowed, int Count, DateTime WindowStartUtc, DateTime ResetsAtUtc);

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

    /// <summary>Removes any counter held against <paramref name="key"/>. Used by erasure, so a
    /// forgotten address starts with a clean signup allowance rather than inheriting whatever an
    /// earlier attempt (by the same person, or someone else who once tried this address) left
    /// behind.</summary>
    Task ForgetAsync(string key, CancellationToken cancellationToken = default);
}
