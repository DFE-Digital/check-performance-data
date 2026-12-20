namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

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
