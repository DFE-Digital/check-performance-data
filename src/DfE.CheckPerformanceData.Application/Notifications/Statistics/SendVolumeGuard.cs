namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>Whether a send should be refused (over the admin-set ceiling) or merely warned about
/// (unusually large next to recent history). The ceiling is a hard stop; the anomaly is a warning
/// only — it goes ahead either way.</summary>
public sealed record SendVolumeVerdict(bool ExceedsCeiling, bool IsAnomalous, double? TrailingMedian);

/// <summary>
/// The backstop for a send whose audience resolves to "everyone". Two independent checks: an
/// absolute ceiling an administrator sets, and a relative anomaly check against recent sends so a
/// send ten times the usual size still gets a second look even when it is under the ceiling.
/// </summary>
public static class SendVolumeGuard
{
    /// <summary>How many times the trailing median a send must exceed before it counts as anomalous.</summary>
    public const int AnomalyMultiple = 10;

    /// <summary>Fewer than this many earlier sends is not enough history to call anything anomalous.</summary>
    public const int MinimumHistory = 5;

    /// <summary>How many of the most recent sends' recipient counts form the trailing history.</summary>
    public const int TrailingSends = 20;

    public static SendVolumeVerdict Evaluate(int recipients, int ceiling, IReadOnlyList<int> trailingRecipientCounts)
    {
        var exceedsCeiling = recipients > ceiling;

        if (trailingRecipientCounts.Count < MinimumHistory)
        {
            return new SendVolumeVerdict(exceedsCeiling, false, null);
        }

        var median = Median(trailingRecipientCounts);
        var isAnomalous = median > 0 && recipients > AnomalyMultiple * median;

        return new SendVolumeVerdict(exceedsCeiling, isAnomalous, median);
    }

    private static double Median(IReadOnlyList<int> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) / 2d
            : sorted[mid];
    }
}
