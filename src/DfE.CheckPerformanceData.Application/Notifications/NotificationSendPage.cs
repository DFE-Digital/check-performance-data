using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record NotificationSendPage(IReadOnlyList<NotificationSendSummary> Sends, int Total);
