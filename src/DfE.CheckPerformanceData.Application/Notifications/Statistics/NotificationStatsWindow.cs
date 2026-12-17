using DfE.CheckPerformanceData.Application.Analytics;

namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>
/// The resolved date window and bucket size for a page of the statistics dashboard. Takes the
/// current time as a parameter rather than reading it internally, so a test never has to pin a
/// calendar date and never breaks at a day or year boundary — every case derives its expectation
/// from the same <c>now</c> it passed in.
/// </summary>
public sealed record NotificationStatsWindow(
    DateTime FromUtc, DateTime ToUtc, string RangeKey, VolumeBucketSize BucketSize)
{
    public const string DefaultRange = "90d";

    /// <summary>A custom range cannot reach further back than this, however far back it is asked
    /// for. Recipient rows live 13 months and subscriber growth is a slow signal, so this is wider
    /// than the search dashboard's 90-day clamp (which exists because search events are purged at
    /// 90 days). The history purge keeps its rows longer than this.</summary>
    public const int MaxCustomSpanDays = 365;

    /// <summary>
    /// Resolves a range key plus optional custom bounds into a concrete window. <paramref name="from"/>
    /// and <paramref name="to"/> only apply when <paramref name="range"/> is "custom"; <paramref
    /// name="to"/> is read as an inclusive end date (widened to the following midnight) rather than
    /// an exclusive bound, matching what a date-only form field means.
    /// </summary>
    public static NotificationStatsWindow Resolve(
        string? range, DateTime? from, DateTime? to, DateTime nowUtc)
    {
        var presetSpan = range switch
        {
            "30d" => TimeSpan.FromDays(30),
            "90d" => TimeSpan.FromDays(90),
            "12m" => TimeSpan.FromDays(365),
            _ => (TimeSpan?)null
        };

        if (presetSpan is { } span)
        {
            return Build(nowUtc - span, nowUtc, range!);
        }

        if (string.Equals(range, "custom", StringComparison.Ordinal) && from is { } fromRaw && to is { } toRaw)
        {
            var fromUtc = fromRaw.Date;

            // The end date is inclusive: widen to the following midnight so the chosen day's own
            // events are included by a half-open [from, to) comparison, and so from == to spans
            // exactly one day rather than zero. An end date of today or later is clamped to now
            // before the widening, so a far-future date (the last day DateTime can hold) never
            // overflows.
            var toUtc = toRaw.Date >= nowUtc.Date ? nowUtc : toRaw.Date.AddDays(1);

            var earliestAllowed = nowUtc.AddDays(-MaxCustomSpanDays);
            if (fromUtc < earliestAllowed) fromUtc = earliestAllowed;

            if (fromUtc >= toUtc)
            {
                return Default(nowUtc);
            }

            return Build(fromUtc, toUtc, "custom");
        }

        return Default(nowUtc);
    }

    private static NotificationStatsWindow Default(DateTime nowUtc) =>
        Build(nowUtc.AddDays(-90), nowUtc, DefaultRange);

    private static NotificationStatsWindow Build(DateTime fromUtc, DateTime toUtc, string rangeKey) =>
        new(fromUtc, toUtc, rangeKey, BucketSizeFor(toUtc - fromUtc));

    // <= 31 days -> day buckets; <= 120 days -> week buckets; otherwise month buckets.
    private static VolumeBucketSize BucketSizeFor(TimeSpan span)
    {
        if (span <= TimeSpan.FromDays(31)) return VolumeBucketSize.Day;
        if (span <= TimeSpan.FromDays(120)) return VolumeBucketSize.Week;
        return VolumeBucketSize.Month;
    }
}
