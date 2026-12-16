namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record StuckSendRow(Guid SendId, string Subject, DateTime CreatedAtUtc, int Outstanding);
