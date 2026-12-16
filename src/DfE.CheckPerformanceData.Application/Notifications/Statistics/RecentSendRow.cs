namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record RecentSendRow(
    Guid SendId,
    DateTime CreatedAtUtc,
    string Subject,
    Guid? PageNodeId,
    string? PageTitle,
    string? TriggeredBy,
    int Recipients,
    DeliveryBreakdown Delivery,
    int Pending,
    int InFlight,
    int Skipped,
    bool Cancelled,
    bool Completed,
    string Kind = NotificationSendKinds.PageChanged,
    int Held = 0,
    int HeldWaiting = 0,
    /// <summary>True once the recipient purge has deleted this send's per-recipient rows: its
    /// delivery counts are no longer held, which is not the same as zero.</summary>
    bool RecipientsPurged = false);
