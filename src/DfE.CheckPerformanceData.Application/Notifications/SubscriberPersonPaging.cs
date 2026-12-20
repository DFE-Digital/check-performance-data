namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which page of each table the person page shows. The mailing lists and the followed
/// pages are two tables, and each has its own page number. A page size of zero or less means
/// <see cref="AdminListPaging.DefaultPageSize"/>.</summary>
public sealed record SubscriberPersonPaging(int ListsPage, int PagesPage, int PageSize)
{
    /// <summary>The first page of each table, at the default page size.</summary>
    public static SubscriberPersonPaging First { get; } = new(1, 1, AdminListPaging.DefaultPageSize);
}
