using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The administrator asking for a test send, as far as this service needs to know them.</summary>
public sealed record TemplateTestSender(string UserId, string? DisplayName, string? Email);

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
    NotOnGuestList
}

public enum TemplateTestLimit { UserHour, UserDay, Address, Environment }

public sealed record TemplateTestSendResult
{
    public required TemplateTestSendStatus Status { get; init; }
    public TemplateTestLimit? Limit { get; init; }
    public int? LimitValue { get; init; }
    public DateTime? ResetsAtUtc { get; init; }
    public string? MaskedRecipient { get; init; }

    /// <summary>Set alongside <see cref="TemplateTestSendStatus.Logged"/>: which reason the
    /// current Notify mode gives for not having sent this for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}

/// <summary>One row for the "recent test sends" table, already shaped for display.</summary>
public sealed record TemplateTestSendRecord(
    DateTime SentAtUtc, string SentBy, int VersionNumber, string RecipientKind,
    string MaskedRecipient, string Fingerprint, string Outcome);

/// <summary>What the test-send page needs to render its GET.</summary>
public sealed record TemplateTestSendContext(
    Guid TemplateId, string TemplateKey, string TemplateName, int VersionNumber, bool IsPublished,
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

    Task<TemplateTestSendResult> SendToAddressAsync(
        Guid templateId, int versionId, TemplateTestSender sender, string? address,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TemplateTestSendRecord>> RecentAsync(
        Guid templateId, int take = 50, CancellationToken cancellationToken = default);
}
