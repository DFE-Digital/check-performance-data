using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record MailingListIndexViewModel
{
    /// <summary>The page of lists to show, paged by the CMS:PageLength setting.</summary>
    public required AdminListPage<MailingListSummary> Lists { get; init; }

    /// <summary>How many addresses are currently suppressed, for the link to that screen.</summary>
    public required int SuppressedCount { get; init; }

    /// <summary>How many lists exist before any filter, to tell "none yet" from "none match".</summary>
    public int AllListsCount { get; init; }

    /// <summary>The trimmed search text, or null when none was given.</summary>
    public string? Query { get; init; }

    /// <summary>Whether closed lists are included. They are hidden by default.</summary>
    public bool ShowClosed { get; init; }

    /// <summary>The link to another page of the index. It keeps the search text and the closed filter.</summary>
    public string PageUrl(int page)
    {
        var query = Query is null ? "" : $"q={Uri.EscapeDataString(Query)}&";
        var closed = ShowClosed ? "closed=true&" : "";
        return $"/admin/notifications/lists?{query}{closed}page={page}";
    }
}
