using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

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
