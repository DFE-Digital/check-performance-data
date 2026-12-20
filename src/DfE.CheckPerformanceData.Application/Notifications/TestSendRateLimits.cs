
namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The limits on the endpoints that let a request cause mail to an address the caller chose:
/// template test sends, the admin test-email form, the page preview email and a resend from the
/// email log. One class so they all share one allowance — the same limiter keys — and nobody can
/// double theirs by switching forms.
///
/// Checked in order (user-hour, user-day, address, environment) and stops at the first refusal.
/// A refused attempt spends nothing: the limits that passed before the refusal are given back, as
/// the sign-up limits do. An allowed attempt keeps its allowance, unless the caller then sends
/// nothing and calls <see cref="GiveBackAsync"/>.
/// </summary>
public sealed class TestSendRateLimits(
    IRateLimiter rateLimiter, NotificationAbuseSettings abuse, NotificationHostEnvironment environment)
{
    public async Task<TestSendRateLimitRefusal?> CheckAsync(
        string userId, bool isSelf, string? addressHash, CancellationToken cancellationToken = default) =>
        (await AcquireAsync(userId, isSelf, addressHash, cancellationToken)).Refusal;

    /// <summary>
    /// Takes one attempt from each limit. When a limit refuses, the limits taken before it are given
    /// back and the result holds the refusal. Otherwise the result holds what was taken, so a caller
    /// that then sends nothing can give it back.
    /// </summary>
    public async Task<TestSendAllowance> AcquireAsync(
        string userId, bool isSelf, string? addressHash, CancellationToken cancellationToken = default)
    {
        var limits = new List<(string Key, int Limit, TimeSpan Window, TemplateTestLimit Name)>
        {
            ($"test-send:user-hour:{userId}", abuse.TestSendsPerUserPerWindow, abuse.TestSendWindow, TemplateTestLimit.UserHour),
            ($"test-send:user-day:{userId}", abuse.TestSendsPerUserPerDay, abuse.TestSendDayWindow, TemplateTestLimit.UserDay)
        };
        if (!isSelf)
        {
            // The limiter hashes its own key again on top of this, so no form of the address ever
            // reaches the rate-limit table — the HMAC hash is used here rather than the address so
            // that key is derived from a value nobody could dictionary-reverse in the first place.
            limits.Add(($"test-send:addr-day:{addressHash}", abuse.TestSendsPerAddressPerDay, abuse.TestSendDayWindow,
                TemplateTestLimit.Address));
        }
        limits.Add(($"test-send:env-day:{environment.Name}", abuse.TestSendsPerEnvironmentPerDay, abuse.TestSendDayWindow,
            TemplateTestLimit.Environment));

        var taken = new List<(string Key, RateLimitDecision Decision)>();
        foreach (var (key, limit, window, name) in limits)
        {
            var decision = await rateLimiter.AcquireAsync(key, limit, window, cancellationToken);
            if (decision.Allowed)
            {
                taken.Add((key, decision));
                continue;
            }

            var refused = new TestSendAllowance(new TestSendRateLimitRefusal(name, limit, decision.ResetsAtUtc), taken);
            await GiveBackAsync(refused);
            return refused with { Taken = [] };
        }

        return new TestSendAllowance(null, taken);
    }

    /// <summary>
    /// Gives back each attempt that <paramref name="allowance"/> took. Whatever the caller's token
    /// says, so a cancelled request spends nothing.
    /// </summary>
    public async Task GiveBackAsync(TestSendAllowance allowance)
    {
        foreach (var (key, decision) in allowance.Taken)
        {
            await rateLimiter.RefundAsync(key, decision, CancellationToken.None);
        }
    }
}
