namespace DfE.CheckPerformanceData.RulesEngineWorker.Health;

/// <summary>
/// Limits the backlog warning to one each <see cref="Interval"/>. The readiness probe runs every
/// few seconds, and a warning on each probe would flood the log. Registered as a singleton.
/// </summary>
public sealed class NotificationBacklogWarnings
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    private long _lastWarnedTicks = long.MinValue;

    /// <summary>True, and records <paramref name="now"/>, when no warning was given in the last
    /// <see cref="Interval"/>.</summary>
    public bool ShouldWarn(DateTime now)
    {
        while (true)
        {
            var last = Interlocked.Read(ref _lastWarnedTicks);
            if (last != long.MinValue && now.Ticks - last < Interval.Ticks) return false;
            if (Interlocked.CompareExchange(ref _lastWarnedTicks, now.Ticks, last) == last) return true;
        }
    }
}
