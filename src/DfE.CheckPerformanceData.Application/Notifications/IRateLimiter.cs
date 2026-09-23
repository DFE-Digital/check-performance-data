namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// A rolling-window counter keyed by an arbitrary string.
///
/// Deliberately not ASP.NET Core's rate-limiting middleware: the limits here are per email address
/// and per administrator, which are values known only after the request body has been bound and
/// the caller identified. Middleware runs too early to see either.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Records an attempt against <paramref name="key"/> and reports whether it is within the limit.
    /// Returns false once the limit is reached, and keeps counting so a caller who keeps hammering
    /// does not slide back under the limit early.
    /// </summary>
    Task<bool> TryAcquireAsync(
        string key, int limit, TimeSpan window, CancellationToken cancellationToken = default);
}
