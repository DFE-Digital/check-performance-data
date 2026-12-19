namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Everything the person page shows about one address, gathered across every subscriber
/// row that shares it. <see cref="Lists"/> and <see cref="Pages"/> each hold one page of rows.</summary>
public sealed record SubscriberPerson(
    string Email,
    IReadOnlyList<SubscriberAccountRow> Accounts,
    AdminListPage<SubscriberListRow> Lists,
    AdminListPage<SubscriberPageRow> Pages,
    IReadOnlyList<SubscriberRecentEmailRow> RecentEmails,
    SubscriberStatus Status,
    string? SuppressionReason,
    DateTime? SuppressedAtUtc,
    int LiveTokenCount);
