namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One mailing list membership. <paramref name="MailingListId"/> and <paramref name="ListKey"/>
/// let the page link to the list and remove the membership.</summary>
public sealed record SubscriberListRow(
    string ListName, string? FirstName, string? LastName, DateTime JoinedAtUtc, Guid MailingListId, string ListKey);
