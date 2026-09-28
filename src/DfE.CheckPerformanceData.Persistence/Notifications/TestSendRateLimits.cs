using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>What CheckAsync found when a limit refused the attempt — enough for a caller to
/// build its own "try again after {time}" message without knowing which of the four limits it
/// was.</summary>
public sealed record TestSendRateLimitRefusal(TemplateTestLimit Limit, int LimitValue, DateTime ResetsAtUtc);

/// <summary>
/// The limits on the two endpoints that let a request cause mail to an address the caller chose:
/// template test sends and the admin test-email form. One method so both forms share one
/// allowance — the same limiter keys — and nobody can double theirs by switching forms.
///
/// Checked in order (user-hour, user-day, address, environment) and stops at the first refusal:
/// a caller already refused by an earlier limit would be refused by a later one too, and checking
/// on would only spend more of that limit's allowance for no purpose.
/// </summary>
public sealed class TestSendRateLimits(
    IRateLimiter rateLimiter, NotificationAbuseSettings abuse, NotificationHostEnvironment environment)
{
    public async Task<TestSendRateLimitRefusal?> CheckAsync(
        string userId, bool isSelf, string? addressHash, CancellationToken cancellationToken = default)
    {
        var userHour = await rateLimiter.AcquireAsync(
            $"test-send:user-hour:{userId}", abuse.TestSendsPerUserPerWindow, abuse.TestSendWindow, cancellationToken);
        if (!userHour.Allowed)
        {
            return new TestSendRateLimitRefusal(TemplateTestLimit.UserHour, abuse.TestSendsPerUserPerWindow, userHour.ResetsAtUtc);
        }

        var userDay = await rateLimiter.AcquireAsync(
            $"test-send:user-day:{userId}", abuse.TestSendsPerUserPerDay, abuse.TestSendDayWindow, cancellationToken);
        if (!userDay.Allowed)
        {
            return new TestSendRateLimitRefusal(TemplateTestLimit.UserDay, abuse.TestSendsPerUserPerDay, userDay.ResetsAtUtc);
        }

        if (!isSelf)
        {
            // The limiter hashes its own key again on top of this, so no form of the address ever
            // reaches the rate-limit table — the HMAC hash is used here rather than the address so
            // that key is derived from a value nobody could dictionary-reverse in the first place.
            var address = await rateLimiter.AcquireAsync(
                $"test-send:addr-day:{addressHash}", abuse.TestSendsPerAddressPerDay, abuse.TestSendDayWindow, cancellationToken);
            if (!address.Allowed)
            {
                return new TestSendRateLimitRefusal(TemplateTestLimit.Address, abuse.TestSendsPerAddressPerDay, address.ResetsAtUtc);
            }
        }

        var env = await rateLimiter.AcquireAsync(
            $"test-send:env-day:{environment.Name}", abuse.TestSendsPerEnvironmentPerDay, abuse.TestSendDayWindow, cancellationToken);
        if (!env.Allowed)
        {
            return new TestSendRateLimitRefusal(TemplateTestLimit.Environment, abuse.TestSendsPerEnvironmentPerDay, env.ResetsAtUtc);
        }

        return null;
    }
}
