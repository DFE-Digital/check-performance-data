namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>What VerifyAsync found, layered over <see cref="NotifyVerifyOutcome"/> with the two
/// things only the caller (not the SDK wrapper) can know: that there was no key to check at all,
/// and that the caller had already checked too many times this hour.</summary>
public enum NotifyVerifyStatus
{
    Works,
    WorksNoTemplate,
    KeyRejected,
    TemplateNotFound,
    TemplateWrongShape,
    Unreachable,

    /// <summary>Sending is mocked because there is no usable key at all — nothing to check.</summary>
    NoKey,

    /// <summary>Refused by the 20-an-hour-per-user limit before any Notify call was made.</summary>
    RateLimited
}
