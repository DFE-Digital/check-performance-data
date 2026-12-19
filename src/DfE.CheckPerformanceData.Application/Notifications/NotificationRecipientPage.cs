using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record NotificationRecipientPage(IReadOnlyList<NotificationRecipientRow> Rows, int Total);
