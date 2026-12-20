using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.Logging;

// The open sign-up forms have a service-wide limit on confirmation emails. When it is reached, every
// sign-up is refused until the window ends, so an operator must know. One named event, in the 4000s
// range with the other security events, so one alert rule in Logit can match it on EventId.Name.
// The message starts "Sign-up limit reached" because the admin App logs page searches message text.
// Nothing here takes an address or a client key.
public static class SignupLimitLog
{
    public static readonly EventId ServiceWideLimitReached = new(4004, "SignupServiceWideLimitReached");

    // Logged once in each window: by the one request that finds the limit just passed.
    public static void LogServiceWideLimitReached(this ILogger logger, int limit, TimeSpan window) =>
        logger.LogWarning(ServiceWideLimitReached,
            "Sign-up limit reached: the service-wide limit on sign-up confirmation emails ({Limit} in {Window}) was reached. Sign-ups are refused until the window ends.",
            limit, window);
}
