namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record MisconfiguredWidget(
    Guid PageNodeId, string PageTitle, string PagePath, string ListKey, MisconfiguredWidgetReason Reason);
