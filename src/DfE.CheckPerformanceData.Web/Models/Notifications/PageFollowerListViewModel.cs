using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>The Pages list: pages that have followers, with a count for each.</summary>
public sealed record PageFollowerListViewModel
{
    public string? Filter { get; init; }
    public IReadOnlyList<PageFollowerPageRow> Rows { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
