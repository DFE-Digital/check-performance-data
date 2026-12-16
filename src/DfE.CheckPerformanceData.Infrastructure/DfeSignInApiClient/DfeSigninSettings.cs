using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.Infrastructure.Authentication;

namespace DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;

public sealed class DfeSigninSettings : IValidatableObject
{
    public const string SectionName = "DfeSignIn";
    public const int DefaultIdleTimeoutMinutes = 30;
    public const int MinIdleTimeoutMinutes = 1;
    public const int MaxIdleTimeoutMinutes = 1440;
    public const int DefaultRenewalIntervalMinutes = 1;
    public const int MinRenewalIntervalMinutes = 1;
    public const int MaxRenewalIntervalMinutes = 1440;
    public const int DefaultSignInAgeToleranceMinutes = 5;
    public const int MinSignInAgeToleranceMinutes = 0;
    public const int MaxSignInAgeToleranceMinutes = 60;
    public const bool DefaultRequireAuthTime = false;
    public const bool DefaultSingleSessionPerUser = AuthenticationTicketStoreOptions.DefaultSingleSessionPerUser;
    public const bool DefaultAllowUnvalidatedTokens = false;

    public string BaseUrl { get; init; } = string.Empty;
    public required string ApiClientSecret { get; init; }
    public required string ClientId { get; init; }
    public required string Audience { get; init; }
    public string? MetadataAddress { get; init; }
    public string? ClientSecret { get; init; }
    public string? ServiceId { get; init; }

    /// <summary>
    /// When false, the service may read the OpenID Connect metadata over plain HTTP. It does not
    /// change the token checks. The service refuses to start with false outside the Development
    /// environment.
    /// </summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>
    /// When true, the service accepts the ID token of a plain-HTTP identity provider without a
    /// check of its signature, issuer, audience, lifetime or nonce. Use it only for a local mock
    /// that cannot sign tokens. The service always checks the tokens of an HTTPS provider. The
    /// service refuses to start with true outside the Development environment.
    /// </summary>
    public bool AllowUnvalidatedTokens { get; init; } = DefaultAllowUnvalidatedTokens;

    /// <summary>
    /// Minutes before the sign-in cookie expires without a renewal. DfE Sign-in gets the same
    /// limit as the OpenID Connect max_age parameter.
    /// </summary>
    [Range(MinIdleTimeoutMinutes, MaxIdleTimeoutMinutes,
        ErrorMessage = SectionName + ":" + nameof(IdleTimeoutMinutes) + " must be between {1} and {2}.")]
    public int IdleTimeoutMinutes { get; init; } = DefaultIdleTimeoutMinutes;

    /// <summary>
    /// Minutes after the sign-in cookie was issued or last renewed before a request renews it.
    /// ASP.NET Core also renews the cookie in the second half of <see cref="IdleTimeoutMinutes"/>,
    /// so a value larger than that half changes nothing. It must be less than
    /// <see cref="IdleTimeoutMinutes"/>.
    /// </summary>
    [Range(MinRenewalIntervalMinutes, MaxRenewalIntervalMinutes,
        ErrorMessage = SectionName + ":" + nameof(RenewalIntervalMinutes) + " must be between {1} and {2}.")]
    public int RenewalIntervalMinutes { get; init; } = DefaultRenewalIntervalMinutes;

    /// <summary>
    /// Minutes added to <see cref="IdleTimeoutMinutes"/> when the service checks the age of a
    /// DfE Sign-in. It covers a clock difference and the time a user spends on DfE Sign-in pages.
    /// </summary>
    [Range(MinSignInAgeToleranceMinutes, MaxSignInAgeToleranceMinutes,
        ErrorMessage = SectionName + ":" + nameof(SignInAgeToleranceMinutes) + " must be between {1} and {2}.")]
    public int SignInAgeToleranceMinutes { get; init; } = DefaultSignInAgeToleranceMinutes;

    /// <summary>
    /// When true, a DfE Sign-in whose ID token has no usable auth_time claim is refused. Leave it
    /// false until DfE Sign-in sends auth_time. An auth_time that is too old is always refused.
    /// Without auth_time, the service cannot prove a new sign-in.
    /// A browser can remove max_age, and the service does not detect it.
    /// </summary>
    public bool RequireAuthTime { get; init; } = DefaultRequireAuthTime;

    /// <summary>
    /// When true, a user has one sign-in session. A new sign-in ends the earlier session of the
    /// same user, and the earlier browser must sign in again.
    /// </summary>
    public bool SingleSessionPerUser { get; init; } = DefaultSingleSessionPerUser;

    /// <inheritdoc cref="IValidatableObject.Validate(ValidationContext)" />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RenewalIntervalMinutes >= IdleTimeoutMinutes)
        {
            yield return new ValidationResult(
                $"{SectionName}:{nameof(RenewalIntervalMinutes)} must be less than {SectionName}:{nameof(IdleTimeoutMinutes)}.",
                [nameof(RenewalIntervalMinutes), nameof(IdleTimeoutMinutes)]);
        }
    }
}
