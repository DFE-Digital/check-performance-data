using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Health;

public sealed class WorkerHealthOptions
{
    public const string SectionName = "WorkerHealth";

    /// <summary>
    /// How long each readiness check may run. It must stay below the platform's 5-second
    /// liveness probe timeout, so that a timed-out check is logged before the probe ends the request.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.500", "00:00:04", ParseLimitsInInvariantCulture = true)]
    public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
