namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record SubscriberPageRow(
    string PageTitle, Guid PageId, DateTime FollowedSinceUtc, bool PageDeleted,
    string? FirstName = null, string? LastName = null);
