namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Search readiness of an address, for the results table's status tag.</summary>
public enum SubscriberStatus
{
    CanBeEmailed,
    Unconfirmed,
    Suppressed
}
