using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

public sealed class AppLogRetentionOptions
{
    public const string SectionName = "AppLogRetention";

    public const int MaxBatchSize = 50_000;
    public const int MaxBatchesLimit = 1_000;

    /// <summary>The most rows one delete statement removes.</summary>
    [Range(1, MaxBatchSize)]
    public int BatchSize { get; set; } = 5_000;

    /// <summary>The most delete statements one run issues. Together with <see cref="BatchSize"/> this caps the rows removed per run.</summary>
    [Range(1, MaxBatchesLimit)]
    public int MaxBatchesPerRun { get; set; } = 20;
}
