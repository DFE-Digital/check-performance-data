namespace DfE.CheckPerformanceData.Web.Models;

/// <summary>What the shared admin pager needs: the one-based current page, the page count, and the
/// link for a page number (which keeps the filters of the list).</summary>
public sealed record AdminPagerModel(int Page, int TotalPages, Func<int, string> Url);
