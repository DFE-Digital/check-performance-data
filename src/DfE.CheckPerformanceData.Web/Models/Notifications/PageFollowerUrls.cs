using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public static class PageFollowerUrls
{
    /// <summary>The query string for a filter and page number, or an empty string when both are default.</summary>
    public const string DefaultFilterParam = "q";
    public const string DefaultPageParam = "page";

    public static string Query(
        string? filter, int page, string filterParam = DefaultFilterParam, string pageParam = DefaultPageParam)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter)) parts.Add($"{filterParam}={Uri.EscapeDataString(filter)}");
        if (page > 1) parts.Add($"{pageParam}={page}");
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }
}
