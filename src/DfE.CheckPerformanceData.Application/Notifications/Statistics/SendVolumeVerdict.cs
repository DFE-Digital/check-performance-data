namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>Whether a send should be refused (over the admin-set ceiling) or merely warned about
/// (unusually large next to recent history). The ceiling is a hard stop; the anomaly is a warning
/// only — it goes ahead either way.</summary>
public sealed record SendVolumeVerdict(bool ExceedsCeiling, bool IsAnomalous, double? TrailingMedian);
