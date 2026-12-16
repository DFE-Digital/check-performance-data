using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SubscriberSearchViewModel
{
    public required SubscriberSearchQuery Query { get; init; }
    public IReadOnlyList<SubscriberSearchRow> Rows { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
