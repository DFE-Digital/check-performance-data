namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>The reporting window for one dashboard request, and the instant it was worked out at.</summary>
public sealed record ResolvedStatsWindow(NotificationStatsWindow Window, DateTime NowUtc);
