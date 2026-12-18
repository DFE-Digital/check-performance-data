using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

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

    /// <summary>The list name version the rename form loaded. Zero when the page uses its default name.</summary>
    public uint ListVersion { get; init; }

    /// <summary>True when the viewer may open the subscriber page, so each address links to it.</summary>
    public bool CanOpenSubscribers { get; init; }

    /// <summary>Names of the filter and page query parameters, so a screen that already uses `q` or `page` can pick others.</summary>
    public string FilterParam { get; init; } = PageFollowerUrls.DefaultFilterParam;
    public string PageParam { get; init; } = PageFollowerUrls.DefaultPageParam;

    public int TotalPages => PageSize > 0 ? Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize)) : 1;

    public string PageUrl(int page) => $"{BaseUrl}{PageFollowerUrls.Query(Filter, page, FilterParam, PageParam)}{Fragment}";
}
