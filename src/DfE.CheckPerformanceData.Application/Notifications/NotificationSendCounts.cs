using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The counts behind a send's progress tag, and the delivery outcomes for whatever has
/// actually been attempted. <paramref name="Skipped"/> already excludes duplicate-address rows —
/// they were never sendable, so they are not part of what the drain has "processed" — and those
/// are reported separately as <paramref name="Duplicates"/>. Rows held for a summary email are in
/// <paramref name="Held"/> and are not in <paramref name="Skipped"/> either.
/// <paramref name="HeldWaiting"/> is the part of those changes that no summary has taken yet.</summary>
public sealed record NotificationSendCounts(
    int Waiting, int InFlight, int Sent, int Failed, int Skipped, int Duplicates, DeliveryBreakdown Delivery,
    int Held = 0, int HeldWaiting = 0)
{
    public int Processed => Sent + Failed + Skipped;
}
