namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Everything the person page shows about one address, gathered across every subscriber
/// row that shares it.</summary>
public sealed record SubscriberPerson(
    string Email,
    IReadOnlyList<SubscriberAccountRow> Accounts,
    IReadOnlyList<SubscriberListRow> Lists,
    IReadOnlyList<SubscriberPageRow> Pages,
    IReadOnlyList<SubscriberRecentEmailRow> RecentEmails,
    SubscriberStatus Status,
    string? SuppressionReason,
    DateTime? SuppressedAtUtc,
    int LiveTokenCount);
