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
