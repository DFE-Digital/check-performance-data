namespace DfE.CheckPerformanceData.Application.Queue;

public sealed record SustainedBacklog(string QueueName, int Depth, TimeSpan Duration);

/// <summary>
/// Remembers when each queue first went over the depth threshold, and reports the queues that
/// have stayed over it for the configured time. Not thread-safe: one caller, one timer.
/// </summary>
public sealed class QueueBacklogTracker
{
    private readonly Dictionary<string, DateTimeOffset> _overThresholdSince = new(StringComparer.Ordinal);

    public IReadOnlyList<SustainedBacklog> Observe(
        IReadOnlyList<QueueDepth> depths, QueueBacklogOptions options, DateTimeOffset now)
    {
        var over = depths.Where(d => d.Depth > options.DepthThreshold).ToList();

        var recovered = _overThresholdSince.Keys.Except(over.Select(d => d.QueueName)).ToList();
        foreach (var queueName in recovered)
        {
            _overThresholdSince.Remove(queueName);
        }

        var sustained = new List<SustainedBacklog>();
        foreach (var depth in over)
        {
            _overThresholdSince.TryAdd(depth.QueueName, now);
            var duration = now - _overThresholdSince[depth.QueueName];
            if (duration >= options.SustainedFor)
            {
                sustained.Add(new SustainedBacklog(depth.QueueName, depth.Depth, duration));
            }
        }

        return sustained;
    }
}
