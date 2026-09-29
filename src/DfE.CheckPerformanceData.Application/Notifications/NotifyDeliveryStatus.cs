namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The delivery states GOV.UK Notify reports for an email, plus the value this service writes when
/// a message ages out of Notify's own retention window before it resolves.
/// </summary>
public static class NotifyDeliveryStatus
{
    public const string Delivered = "delivered";
    public const string PermanentFailure = "permanent-failure";
    public const string TemporaryFailure = "temporary-failure";
    public const string TechnicalFailure = "technical-failure";
    public const string UnknownAfterRetention = "unknown-after-retention";

    /// <summary>
    /// Notify's own terminal values. <c>created</c>, <c>sending</c>, <c>pending</c> and anything
    /// unrecognised are transient: not written, polled again on the next pass.
    /// </summary>
    public static bool IsTerminalFromNotify(string? status) => status is Delivered or PermanentFailure
        or TemporaryFailure or TechnicalFailure;
}

/// <summary>Why an address was automatically suppressed.</summary>
public static class SuppressionReasons
{
    public const string PermanentFailure = "permanent-failure";
    public const string RepeatedTemporaryFailure = "repeated-temporary-failure";

    /// <summary>An administrator turned emails to this address off — not evidence of a bad
    /// address, so the sign-in address-change lift (bounce-only) must never clear it.</summary>
    public const string Manual = "manual";
}
