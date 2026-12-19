namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>Why a sign-up widget cannot reach a working list.</summary>
public enum MisconfiguredWidgetReason
{
    NoListKey,
    NoSuchList,
    ListClosed
}
