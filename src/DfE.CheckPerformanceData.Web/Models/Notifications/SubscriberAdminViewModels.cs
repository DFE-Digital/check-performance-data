using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>Parses and validates the search box's <c>q</c>/<c>page</c> query values. A blank term
/// is not an error — it is the empty form — but a too-short or too-long one is.</summary>
public sealed record SubscriberSearchQuery
{
    public const int MinLength = 2;
    public const int MaxLength = 200;

    public string? Term { get; init; }
    public int Page { get; init; } = 1;
    public string? Error { get; init; }

    public bool HasSearch => Error is null && !string.IsNullOrWhiteSpace(Term);

    public static SubscriberSearchQuery Parse(string? q, string? page)
    {
        var pageNumber = 1;
        if (!string.IsNullOrWhiteSpace(page) && long.TryParse(page, out var parsed))
        {
            pageNumber = parsed switch
            {
                < 1 => 1,
                > int.MaxValue => int.MaxValue,
                _ => (int)parsed
            };
        }

        if (string.IsNullOrWhiteSpace(q))
        {
            return new SubscriberSearchQuery { Term = null, Page = pageNumber };
        }

        var trimmed = q.Trim();
        if (trimmed.Length < MinLength)
        {
            return new SubscriberSearchQuery
            {
                Term = q, Page = pageNumber, Error = "Enter at least 2 characters to search"
            };
        }

        if (trimmed.Length > MaxLength)
        {
            return new SubscriberSearchQuery
            {
                Term = q, Page = pageNumber, Error = "Search must be 200 characters or fewer"
            };
        }

        return new SubscriberSearchQuery { Term = trimmed, Page = pageNumber };
    }
}

public sealed record SubscriberSearchViewModel
{
    public required SubscriberSearchQuery Query { get; init; }
    public IReadOnlyList<SubscriberSearchRow> Rows { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record SubscriberPersonViewModel
{
    public required Guid Id { get; init; }
    public required SubscriberPerson Person { get; init; }
    public bool CanErase { get; init; }
    public bool CanSeeLists { get; init; }
    public bool CanSeeSends { get; init; }
    /// <summary>The viewer can open the page editor, so followed page titles link to it.</summary>
    public bool CanSeePages { get; init; }

    /// <summary>The viewer holds the Pages (page followers) grant, so they can stop a page follow.</summary>
    public bool CanManageFollows { get; init; }

    public bool CanSeeEmailLog { get; init; }
}

public sealed record SubscriberSuppressionActionViewModel
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public string? SuppressionReason { get; init; }

    /// <summary>True when one of the address's rows was left by an erasure request that chose to
    /// keep it blocked — turning emails back on is refused for as long as this is true.</summary>
    public bool Blocked { get; init; }
}

public sealed record SubscriberEraseViewModel
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public int AccountCount { get; init; }
    public int ListCount { get; init; }
    public int PageCount { get; init; }
    public int SentEmailCount { get; init; }
    public string? Choice { get; init; }
    public bool Confirmed { get; init; }
    public string? ChoiceError { get; init; }
    public string? ConfirmError { get; init; }
}
