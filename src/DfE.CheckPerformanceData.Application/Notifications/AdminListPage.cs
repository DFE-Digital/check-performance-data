namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of an admin list. <see cref="Total"/> counts the rows that match the filter.
/// <see cref="Unfiltered"/> counts the rows before any filter, to tell "none yet" from "none match".</summary>
public sealed record AdminListPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize, int Unfiltered)
{
    public int TotalPages => PageSize <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));

    /// <summary>The page number to show for a requested one: at least 1, at most the last page.</summary>
    public static int Clamp(int requested, int total, int pageSize)
    {
        var last = pageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        return Math.Clamp(requested, 1, last);
    }

    /// <summary>Cuts one page from rows already in memory.</summary>
    public static AdminListPage<T> Slice(IReadOnlyList<T> all, int requestedPage, int pageSize, int? unfiltered = null)
    {
        var size = pageSize > 0 ? pageSize : Math.Max(1, all.Count);
        var page = Clamp(requestedPage, all.Count, size);
        return new AdminListPage<T>(
            all.Skip((page - 1) * size).Take(size).ToList(), all.Count, page, size, unfiltered ?? all.Count);
    }
}
