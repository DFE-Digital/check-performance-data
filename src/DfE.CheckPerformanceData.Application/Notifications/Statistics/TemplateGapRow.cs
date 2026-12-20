namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>A template with nothing in use right now, or whose live version is about to end with
/// nothing scheduled to follow it.</summary>
public sealed record TemplateGapRow(
    string Key, string Name, bool IsRequired, int? LiveVersion, DateTime? LiveEndsUtc,
    int? NextScheduledVersion, DateTime? NextScheduledFromUtc);
