namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public interface INotificationHealthService
{
    Task<NotificationHealthReport> GetReportAsync(CancellationToken ct = default);
}
