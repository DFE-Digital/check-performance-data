using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.Application.Queue;

/// <summary>When the worker logs the <c>QueueBacklogSustained</c> event.</summary>
public sealed class QueueBacklogOptions
{
    public const string SectionName = "QueueBacklog";

    /// <summary>A queue that holds more messages than this is over the threshold.</summary>
    [Range(1, int.MaxValue)]
    public int DepthThreshold { get; set; } = 50;

    /// <summary>How long a queue must stay over the threshold before the event is logged.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00", ParseLimitsInInvariantCulture = true)]
    public TimeSpan SustainedFor { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How often the worker reads the queue depths.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00", ParseLimitsInInvariantCulture = true)]
    public TimeSpan SampleInterval { get; set; } = TimeSpan.FromMinutes(1);
}
