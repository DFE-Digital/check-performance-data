namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of an admin list. <see cref="Total"/> counts the rows that match the filter.
/// <see cref="Page"/> is the page shown: the page asked for, kept between 1 and the last page.</summary>
public sealed record AdminListPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => AdminListPaging.LastPage(Total, PageSize);

    public AdminListPage<TOut> Select<TOut>(Func<T, TOut> map) =>
        new(Items.Select(map).ToList(), Total, Page, PageSize);
}

/// <summary>The page arithmetic that every paged admin list shares. The page size comes from the
/// <c>CMS:PageLength</c> setting; a size of zero or less means <see cref="DefaultPageSize"/>.</summary>
public static class AdminListPaging
{
    public const int DefaultPageSize = 20;

    public static int Size(int pageSize) => pageSize > 0 ? pageSize : DefaultPageSize;

    public static int LastPage(int total, int pageSize) =>
        Math.Max(1, (int)Math.Ceiling(total / (double)Size(pageSize)));

    /// <summary>The page to show for a requested one: at least 1, at most the last page.</summary>
    public static int Clamp(int requested, int total, int pageSize) =>
        Math.Clamp(requested, 1, LastPage(total, pageSize));
}
