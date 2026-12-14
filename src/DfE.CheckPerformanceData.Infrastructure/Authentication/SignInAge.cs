using System.Globalization;
using System.IdentityModel.Tokens.Jwt;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

/// <summary>
/// Reads the auth_time claim of an ID token and compares its age with the limit.
/// <see cref="IsRefused"/> decides which results stop the sign-in.
/// </summary>
internal static class SignInAge
{
    private static readonly long MaxUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    public static bool IsRefused(SignInAgeResult result, bool requireAuthTime) =>
        result == SignInAgeResult.TooOld
        || (result == SignInAgeResult.NoUsableAuthTime && requireAuthTime);

    public static SignInAgeCheck Check(
        JwtSecurityToken? idToken, TimeSpan limit, TimeSpan tolerance, DateTimeOffset now)
    {
        var authTime = idToken?.Claims
            .FirstOrDefault(claim => claim.Type == JwtRegisteredClaimNames.AuthTime)?.Value;

        if (!long.TryParse(authTime, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > MaxUnixSeconds)
        {
            return new SignInAgeCheck(SignInAgeResult.NoUsableAuthTime, null);
        }

        var age = now - DateTimeOffset.FromUnixTimeSeconds(seconds);
        return new SignInAgeCheck(
            age <= limit + tolerance ? SignInAgeResult.WithinLimit : SignInAgeResult.TooOld, age);
    }
}

internal enum SignInAgeResult
{
    NoUsableAuthTime,
    TooOld,
    WithinLimit,
}

internal readonly record struct SignInAgeCheck(SignInAgeResult Result, TimeSpan? Age);
