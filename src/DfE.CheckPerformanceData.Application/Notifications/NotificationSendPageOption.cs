using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page that has at least one send, for the history's page filter. A deleted page is
/// still listed, so its sends stay reachable.</summary>
public sealed record NotificationSendPageOption(Guid Id, string Title, bool Deleted);
