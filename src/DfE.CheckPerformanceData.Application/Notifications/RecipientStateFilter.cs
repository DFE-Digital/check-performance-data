namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The recipient-table filter on the send history's drill-in.</summary>
public enum RecipientStateFilter
{
    All,
    Failed,
    NotSent,
    Waiting,
    Sent
}
