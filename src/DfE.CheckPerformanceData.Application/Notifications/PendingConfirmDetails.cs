namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a confirm link carries from the moment it is minted: when it stops working, the names
/// typed with the request, and the page the sign-up came from. Given at mint so the link is one
/// complete insert, never a row that is live for a moment with no expiry.
/// </summary>
public sealed record PendingConfirmDetails(
    DateTime ExpiresAtUtc, SubscriberNames Names, Guid? SourcePageNodeId);
