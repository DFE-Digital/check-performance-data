namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>How many send headers and subscription events one purge run deleted.</summary>
public sealed record NotificationHistoryPurgeResult(int Sends, int Events);
