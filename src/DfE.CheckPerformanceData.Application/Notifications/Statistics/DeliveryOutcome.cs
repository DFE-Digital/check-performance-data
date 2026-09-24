namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>
/// What happened to one email, for reporting. Six categories rather than Notify's own delivery
/// statuses: <see cref="NotAccepted"/> is Notify refusing the request outright (an outbox row with
/// no delivery status at all), which is not a delivery outcome and not the same thing as
/// <see cref="TechnicalFailure"/> — Notify's own term for a fault on its side.
/// </summary>
public enum DeliveryOutcome
{
    Delivered,
    TemporaryFailure,
    PermanentFailure,
    TechnicalFailure,
    NotAccepted,

    /// <summary>Sent but not yet reconciled, or reconciliation gave up after Notify's retention
    /// window passed.</summary>
    Unknown
}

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

/// <summary>The tile-level, three-way collapse of the six outcomes: delivered, failed
/// (the sum of the four failure outcomes) and unknown, always summing to <see cref="Attempted"/>.</summary>
public sealed record DeliveryBreakdown(int Delivered, int Failed, int Unknown)
{
    public int Attempted => Delivered + Failed + Unknown;

    /// <summary>0 when nothing was attempted — never NaN.</summary>
    public double RatePercent => Attempted == 0 ? 0d : 100d * Delivered / Attempted;

    public static DeliveryBreakdown From(IEnumerable<(DeliveryOutcome Outcome, int Count)> counts)
    {
        var delivered = 0;
        var failed = 0;
        var unknown = 0;

        foreach (var (outcome, count) in counts)
        {
            if (outcome == DeliveryOutcome.Delivered) delivered += count;
            else if (DeliveryOutcomes.IsFailure(outcome)) failed += count;
            else unknown += count;
        }

        return new DeliveryBreakdown(delivered, failed, unknown);
    }
}
