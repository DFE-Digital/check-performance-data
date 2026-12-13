using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The administrator asking for a test send, as far as this service needs to know them.</summary>
public sealed record TemplateTestSender(string UserId, string? DisplayName, string? Email)
{
    /// <summary>Who the email log names as the sender: the admin's address when there is one (it is
    /// masked when shown), otherwise the sign-in id.</summary>
    public string SentBy => string.IsNullOrWhiteSpace(Email) ? UserId : Email;
}

public enum TemplateTestSendStatus
{
    Sent,
    Logged,
    NoSuchVersion,
    NoIdentity,
    NoOwnAddress,
    InvalidAddress,
    LinkRejected,
    RateLimited,
    SendFailed,
    NotOnGuestList,
    /// <summary>The address is suppressed (earlier emails to it bounced, or an administrator blocked it). Nothing was sent.</summary>
    Suppressed
}

public enum TemplateTestLimit { UserHour, UserDay, Address, Environment }

public sealed record TemplateTestSendResult
{
    public required TemplateTestSendStatus Status { get; init; }
    public TemplateTestLimit? Limit { get; init; }
    public int? LimitValue { get; init; }
    public DateTime? ResetsAtUtc { get; init; }

    /// <summary>Set alongside <see cref="TemplateTestSendStatus.RateLimited"/>: when the service
    /// refused the send, by its own clock. The message compares <see cref="ResetsAtUtc"/> with
    /// this, never with the clock at render time.</summary>
    public DateTime? RefusedAtUtc { get; init; }
    public string? MaskedRecipient { get; init; }

    /// <summary>Set alongside <see cref="TemplateTestSendStatus.Logged"/>: which reason the
    /// current Notify mode gives for not having sent this for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}

/// <summary>One row for the "recent test sends" table, already shaped for display.</summary>
public sealed record TemplateTestSendRecord(
    DateTime SentAtUtc, string SentBy, int VersionNumber, string RecipientKind,
    string MaskedRecipient, string Fingerprint, string Outcome);

/// <summary>One address's outcome from a multi-address template test send — either attempted
/// (Status carries what happened) or refused by a rate limit (Limit/LimitValue say which).</summary>
public sealed record TemplateTestRecipientResult(
    string MaskedRecipient, TemplateTestSendStatus Status, TemplateTestLimit? Limit, int? LimitValue,
    NotifyMockReason? MockReason);

/// <summary>
/// The result of SendToAddressesAsync. Status carries a whole-batch failure (no such version, no
/// identity, or the address list itself was invalid/empty/too long, in which case
/// AddressListError has the message) — TemplateTestSendStatus.Sent means the batch ran and
/// Results holds one entry per address.
/// </summary>
public sealed record TemplateTestSendBatchResult
{
    public required TemplateTestSendStatus Status { get; init; }
    public string? AddressListError { get; init; }
    public IReadOnlyList<TemplateTestRecipientResult> Results { get; init; } = [];
}

/// <summary>What the test-send page needs to render its GET.</summary>
public sealed record TemplateTestSendContext(
    Guid TemplateId, string TemplateKey, string TemplateName, int VersionNumber, bool IsLive,
    string PreviewSubject, IReadOnlyList<string> MarkdownWarnings);

/// <summary>
/// Sends a test of one email template version to an administrator or to an address they type,
/// entirely from sample data — never a real subscriber's details — behind per-user, per-destination
/// and per-environment limits, with every attempt that passes those limits audited by a keyed hash
/// of the recipient rather than the address itself.
/// </summary>
public interface ITemplateTestSendService
{
    Task<TemplateTestSendContext?> GetContextAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default);

    Task<TemplateTestSendResult> SendToSelfAsync(
        Guid templateId, int versionId, TemplateTestSender sender, CancellationToken cancellationToken = default);

    Task<TemplateTestSendBatchResult> SendToAddressesAsync(
        Guid templateId, int versionId, TemplateTestSender sender, string? raw,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TemplateTestSendRecord>> RecentAsync(
        Guid templateId, int take = 50, CancellationToken cancellationToken = default);
}
