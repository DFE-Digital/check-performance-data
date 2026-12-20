namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of the subscriber search. <see cref="Page"/> is the page shown: a page beyond
/// the end shows the last page.</summary>
public sealed record SubscriberSearchPage(IReadOnlyList<SubscriberSearchRow> Rows, int Total, int Page = 1);
