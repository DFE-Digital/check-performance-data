using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record MailingListIndexViewModel
{
    public required IReadOnlyList<MailingListSummary> Lists { get; init; }

    /// <summary>How many addresses are currently suppressed, for the link to that screen.</summary>
    public required int SuppressedCount { get; init; }

    /// <summary>How many lists exist before any filter, to tell "none yet" from "none match".</summary>
    public int AllListsCount { get; init; }

    /// <summary>The trimmed search text, or null when none was given.</summary>
    public string? Query { get; init; }

    /// <summary>Whether closed lists are included. They are hidden by default.</summary>
    public bool ShowClosed { get; init; }

    /// <summary>The page shown, from 1.</summary>
    public int Page { get; init; } = 1;

    public int TotalPages { get; init; } = 1;

    /// <summary>The link to a page of this list, keeping the search and the closed filter.</summary>
    public string PageUrl(int page)
    {
        var parts = new List<string>();
        if (Query is not null) parts.Add($"q={Uri.EscapeDataString(Query)}");
        if (ShowClosed) parts.Add("closed=true");
        if (page > 1) parts.Add($"page={page}");
        return "/admin/notifications/lists" + (parts.Count == 0 ? "" : "?" + string.Join("&", parts));
    }
}
