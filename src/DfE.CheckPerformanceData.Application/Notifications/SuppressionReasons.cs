namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Why an address was automatically suppressed.</summary>
public static class SuppressionReasons
{
    public const string PermanentFailure = "permanent-failure";
    public const string RepeatedTemporaryFailure = "repeated-temporary-failure";

    /// <summary>An administrator turned emails to this address off — not evidence of a bad
    /// address, so the sign-in address-change lift (bounce-only) must never clear it.</summary>
    public const string Manual = "manual";
}
