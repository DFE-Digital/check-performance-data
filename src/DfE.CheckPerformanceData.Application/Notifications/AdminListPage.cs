namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of an admin list. <see cref="Total"/> counts the rows that match the filter.
/// <see cref="Page"/> is the page shown: the page asked for, kept between 1 and the last page.</summary>
public sealed record AdminListPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => AdminListPaging.LastPage(Total, PageSize);

    public AdminListPage<TOut> Select<TOut>(Func<T, TOut> map) =>
        new(Items.Select(map).ToList(), Total, Page, PageSize);
}
