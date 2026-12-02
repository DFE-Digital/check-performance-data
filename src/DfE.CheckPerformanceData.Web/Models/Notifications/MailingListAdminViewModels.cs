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
}

/// <summary>Create and edit share one view (<c>Edit.cshtml</c>) and one bound shape. In edit mode
/// <see cref="Key"/> travels as a hidden field so a tampered value is detectable — see
/// <c>MailingListAdminController.KeyImmutableMessage</c>.</summary>
public sealed class MailingListFormViewModel
{
    public bool IsNew { get; set; }
    public string? Key { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public NameCollection NameCollection { get; set; } = NameCollection.None;
}

public sealed record MailingListDetailViewModel
{
    public required MailingListSummary Summary { get; init; }
    public required MailingListFilterQuery Query { get; init; }
    public IReadOnlyList<FilterError> Errors { get; init; } = [];
    public IReadOnlyList<MailingListMember> Members { get; init; } = [];
    public required int Total { get; init; }
    public required int Page { get; init; }
    public required int PageSize { get; init; }
    public required bool CanExport { get; init; }
    public bool CanOpenSubscribers { get; init; }
    public required string ExportUrl { get; init; }
    public MailingListFilterOptions FilterOptions { get; init; } =
        new() { OrganisationTypeIds = [], LocalAuthorities = [] };

    public int TotalPages => PageSize <= 0 || Total <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public sealed record MailingListDeleteViewModel
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required int TotalMembers { get; init; }
}

public sealed record MailingListCloseViewModel
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required int TotalMembers { get; init; }
}
