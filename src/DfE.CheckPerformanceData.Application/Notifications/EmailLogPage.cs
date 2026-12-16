namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of the email log. A search counts its matches only up to a cap:
/// <paramref name="TotalIsCapped"/> says more rows match than <paramref name="Total"/>.</summary>
public sealed record EmailLogPage(IReadOnlyList<EmailLogEntryView> Entries, int Total, bool TotalIsCapped = false);
