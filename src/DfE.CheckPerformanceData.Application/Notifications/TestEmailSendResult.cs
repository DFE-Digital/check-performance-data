using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record TestEmailSendResult
{
    public required TestEmailStatus Status { get; init; }
    public string? MaskedRecipient { get; init; }

    /// <summary>Set alongside <see cref="TestEmailStatus.Logged"/>: which reason the current
    /// Notify mode gives for not having sent this for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}
