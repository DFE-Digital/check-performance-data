using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

internal static class AdminListQueryPaging
{
    /// <summary>Counts the rows, keeps the requested page between 1 and the last page, and reads that
    /// page only. The query must already have a full order, with a unique last key, so that a row
    /// cannot show on two pages or on none.</summary>
    public static async Task<AdminListPage<T>> ToAdminPageAsync<T>(
        this IQueryable<T> ordered, int page, int pageSize, CancellationToken cancellationToken)
    {
        var size = AdminListPaging.Size(pageSize);
        var total = await ordered.CountAsync(cancellationToken);
        var current = AdminListPaging.Clamp(page, total, size);
        var items = await ordered.Skip((current - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new AdminListPage<T>(items, total, current, size);
    }
}
