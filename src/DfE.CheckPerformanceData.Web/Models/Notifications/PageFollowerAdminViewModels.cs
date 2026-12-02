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

/// <summary>A page and its follower list, as shown on the Pages detail screen.</summary>
public sealed record PageFollowerDetailViewModel
{
    public required PageFollowerPageInfo Page { get; init; }
    public required PageFollowersPartialModel Followers { get; init; }
    /// <summary>True when the admin may open the send history. The sends below are empty if not.</summary>
    public bool CanSeeSends { get; init; }
    /// <summary>The newest sends about this page.</summary>
    public IReadOnlyList<NotificationSendSummary> RecentSends { get; init; } = [];
    /// <summary>How many sends there are about this page, all told.</summary>
    public int TotalSends { get; init; }
}

/// <summary>
/// Model of the shared follower list (<c>Views/Shared/Notifications/_PageFollowers.cshtml</c>).
/// <see cref="BaseUrl"/> is the address of the screen that shows the list, with no query string.
/// <see cref="Fragment"/> is an optional anchor such as <c>#subscribers</c>, added to the filter
/// and paging links. <see cref="ReturnUrl"/> is the local address the unsubscribe form sends the
/// user back to.
/// </summary>
public sealed record PageFollowersPartialModel
{
    public required Guid PageId { get; init; }
    public IReadOnlyList<PageFollowerRow> Rows { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? Filter { get; init; }
    public required string BaseUrl { get; init; }
    public string Fragment { get; init; } = "";
    public required string ReturnUrl { get; init; }

    /// <summary>The name of the page's follower list. Null when it could not be read.</summary>
    public PageListName? ListName { get; init; }

    /// <summary>True when the user may change the list name. False for a deleted page.</summary>
    public bool CanRenameList { get; init; }

    /// <summary>True when the viewer may open the subscriber page, so each address links to it.</summary>
    public bool CanOpenSubscribers { get; init; }

    /// <summary>Names of the filter and page query parameters, so a screen that already uses `q` or `page` can pick others.</summary>
    public string FilterParam { get; init; } = PageFollowerUrls.DefaultFilterParam;
    public string PageParam { get; init; } = PageFollowerUrls.DefaultPageParam;

    public int TotalPages => PageSize > 0 ? Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize)) : 1;

    public string PageUrl(int page) => $"{BaseUrl}{PageFollowerUrls.Query(Filter, page, FilterParam, PageParam)}{Fragment}";
}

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

/// <summary>
/// The Subscribers tab of the page editor. Every editor sees <see cref="Count"/>; only a user who
/// holds both the page-followers and the subscribers sections gets <see cref="Followers"/>.
/// </summary>
public sealed record PageFollowersTabModel
{
    public required Guid PageId { get; init; }
    public int Count { get; init; }
    public bool CanSeeFollowers { get; init; }
    public PageFollowersPartialModel? Followers { get; init; }

    /// <summary>The name of the page's follower list, shown to every editor.</summary>
    public PageListName? ListName { get; init; }

    /// <summary>The key under which the page editor puts <see cref="ListName"/> for the widget editors.</summary>
    public const string ListNameViewDataKey = "PageFollowerListName";

    /// <summary>The tab's label: the count in brackets, but only when someone follows the page.</summary>
    public string Label => Count > 0 ? $"Subscribers ({Count})" : "Subscribers";
}
