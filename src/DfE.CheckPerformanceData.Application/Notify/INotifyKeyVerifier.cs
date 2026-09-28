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

public sealed record NotifyVerifyResult
{
    public required NotifyVerifyStatus Status { get; init; }

    /// <summary>Set alongside <see cref="NotifyVerifyStatus.RateLimited"/>.</summary>
    public DateTime? ResetsAtUtc { get; init; }

    /// <summary>Set alongside <see cref="NotifyVerifyStatus.RateLimited"/>: the limit that refused
    /// it, so the message names the actual configured number rather than a literal.</summary>
    public int? LimitValue { get; init; }
}

/// <summary>
/// Checks the effective GOV.UK Notify API key and email template id from the admin settings page,
/// without sending anything. Limited per administrator and audited under EntityType
/// NotifyServiceSettings, Action KeyVerified — never with the key or its hash, since the outcome
/// alone says everything the audit trail needs.
/// </summary>
public interface INotifyKeyVerifier
{
    Task<NotifyVerifyResult> VerifyAsync(string userId, CancellationToken cancellationToken = default);
}
