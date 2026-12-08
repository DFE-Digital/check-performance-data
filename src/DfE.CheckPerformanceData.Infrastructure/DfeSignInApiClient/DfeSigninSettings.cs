using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;

public sealed class DfeSigninSettings
{
    public const string SectionName = "DfeSignIn";
    public const int DefaultIdleTimeoutMinutes = 30;
    public const int MinIdleTimeoutMinutes = 1;
    public const int MaxIdleTimeoutMinutes = 1440;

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
}
