namespace DfE.CheckPerformanceData.Application.Notifications;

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
