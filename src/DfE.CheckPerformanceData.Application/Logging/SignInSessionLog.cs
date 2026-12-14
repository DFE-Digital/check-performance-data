using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.Logging;

/// <summary>
/// Log lines for a sign-in session that the service ends because the user has a newer one.
/// The user id is the only identifier. The session key is never logged.
/// </summary>
public static class SignInSessionLog
{
    public static readonly EventId SessionEnded = new(4002, "SignInSessionEnded");

    public static void EarlierSessionEnded(this ILogger logger, string userId) =>
        logger.LogInformation(SessionEnded,
            "Sign-in session ended: user {UserId} signed in again, and the earlier session was removed",
            userId);

    public static void SupersededSessionRemoved(this ILogger logger, string userId) =>
        logger.LogInformation(SessionEnded,
            "Sign-in session ended: a session of user {UserId} was removed at renewal, because a newer session is current",
            userId);
}
