namespace DfE.CheckPerformanceData.Application.Common;

/// <summary>
/// The number of rows to skip for one page of a list. A page number comes from a query string, so
/// it can be any int. In int arithmetic a large one wraps to a negative OFFSET, which the database
/// refuses. This works in long arithmetic and holds the result between 0 and int.MaxValue.
/// </summary>
public static class PageOffset
{
    public static int Skip(int page, int pageSize) =>
        (int)Math.Clamp(((long)page - 1) * pageSize, 0, int.MaxValue);
}
