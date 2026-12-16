namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What happened when an admin set or cleared a page's list name.</summary>
public enum PageListNameResult
{
    Saved,
    Cleared,
    Duplicate,
    TooLong,
    PageNotFound
}
