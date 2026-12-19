using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One recipient row, already masked — the service never returns a full address, so no
/// view further down the chain can show one by accident.</summary>
public sealed record NotificationRecipientRow(
    Guid Id, string MaskedEmail, string Status, string? SkipReason,
    DeliveryOutcome? Delivery, int Attempts, string? LastError, DateTime? SentAtUtc, DateTime? NextAttemptAtUtc);
