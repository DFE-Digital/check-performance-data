using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;

public sealed class DfeSigninSettings
{
    public const string SectionName = "DfeSignIn";
    public const int DefaultIdleTimeoutMinutes = 30;
    public const int MinIdleTimeoutMinutes = 1;
    public const int MaxIdleTimeoutMinutes = 1440;
    public const int DefaultRenewalIntervalMinutes = 1;
    public const int MinRenewalIntervalMinutes = 1;
    public const int MaxRenewalIntervalMinutes = 1440;

    public string BaseUrl { get; init; } = string.Empty;
    public required string ApiClientSecret { get; init; }
    public required string ClientId { get; init; }
    public required string Audience { get; init; }
    public string? MetadataAddress { get; init; }
    public string? ClientSecret { get; init; }
    public string? ServiceId { get; init; }
    public bool RequireHttpsMetadata { get; set; } = true;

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
    /// so a value larger than that half changes nothing.
    /// </summary>
    [Range(MinRenewalIntervalMinutes, MaxRenewalIntervalMinutes,
        ErrorMessage = SectionName + ":" + nameof(RenewalIntervalMinutes) + " must be between {1} and {2}.")]
    public int RenewalIntervalMinutes { get; init; } = DefaultRenewalIntervalMinutes;
}
