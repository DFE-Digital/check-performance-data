namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record SubscriberSearchPage(IReadOnlyList<SubscriberSearchRow> Rows, int Total);
