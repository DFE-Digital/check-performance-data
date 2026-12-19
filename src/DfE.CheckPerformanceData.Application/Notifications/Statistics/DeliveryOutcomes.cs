namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>Classifies a recipient row's outbox status and Notify delivery status into one
/// <see cref="DeliveryOutcome"/>. One classifier, so the mapping exists exactly once in the
/// codebase rather than being re-derived by each SQL query that needs it.</summary>
public static class DeliveryOutcomes
{
    /// <param name="status">The outbox row's own status: Pending, Sending, Sent, Skipped or
    /// Failed.</param>
    /// <param name="deliveryStatus">Notify's reported delivery status, if any has been recorded.</param>
    public static DeliveryOutcome Classify(string status, string? deliveryStatus)
    {
        if (string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(deliveryStatus))
        {
            return DeliveryOutcome.NotAccepted;
        }

        return deliveryStatus?.ToLowerInvariant() switch
        {
            NotifyDeliveryStatus.Delivered => DeliveryOutcome.Delivered,
            NotifyDeliveryStatus.TemporaryFailure => DeliveryOutcome.TemporaryFailure,
            NotifyDeliveryStatus.PermanentFailure => DeliveryOutcome.PermanentFailure,
            NotifyDeliveryStatus.TechnicalFailure => DeliveryOutcome.TechnicalFailure,
            _ => DeliveryOutcome.Unknown
        };
    }

    public static bool IsFailure(DeliveryOutcome outcome) => outcome
        is DeliveryOutcome.TemporaryFailure or DeliveryOutcome.PermanentFailure
        or DeliveryOutcome.TechnicalFailure or DeliveryOutcome.NotAccepted;

    public static string Label(DeliveryOutcome outcome) => outcome switch
    {
        DeliveryOutcome.Delivered => "Delivered",
        DeliveryOutcome.TemporaryFailure => "Temporary failure",
        DeliveryOutcome.PermanentFailure => "Permanent failure",
        DeliveryOutcome.TechnicalFailure => "Technical failure",
        DeliveryOutcome.NotAccepted => "Not accepted",
        DeliveryOutcome.Unknown => "Unknown",
        _ => outcome.ToString()
    };
}
