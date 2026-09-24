using System.Globalization;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>One validation problem on a bound query-string field, named for the input it belongs
/// to so an error summary can link straight to it.</summary>
public sealed record FilterError(string Field, string Message);

/// <summary>
/// The mailing-list membership filter as it travels in a query string. Every property is a bare
/// string so an unparseable value becomes a visible error rather than a silent model-binder 400 —
/// the same reasoning as the date fields on <c>AppLogsController</c> and the page parameter on
/// <c>SearchAnalyticsController</c>.
///
/// This is also the one place that turns a filter back into a query string, via
/// <see cref="ToQueryString"/>. The pager and the export button both build their links through it,
/// which is what makes "the export matches what the screen showed" a structural guarantee rather
/// than something two separate bits of view code have to happen to agree on.
/// </summary>
public sealed partial class MailingListFilterQuery
{
    public string? Status { get; set; }
    public string? Q { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? OrgType { get; set; }
    public string? La { get; set; }
    public string? Seen { get; set; }
    public string? Page { get; set; }

    /// <summary>The page to show. Navigation, not a filter: an unparseable or non-positive value
    /// falls back to page 1 rather than becoming a validation error.</summary>
    public int PageNumber =>
        int.TryParse(Page, NumberStyles.Integer, CultureInfo.InvariantCulture, out var page) && page >= 1
            ? page
            : 1;

    /// <summary>Parses every field. On success, <paramref name="filter"/> is the equivalent
    /// <see cref="MailingListMemberFilter"/> and <paramref name="errors"/> is empty; on failure,
    /// <paramref name="filter"/> is a harmless default and <paramref name="errors"/> names every
    /// field that failed, so a single malformed input never hides the others.</summary>
    public bool TryParse(out MailingListMemberFilter filter, out IReadOnlyList<FilterError> errors)
    {
        var found = new List<FilterError>();

        var status = ParseStatus(found);
        var from = ParseDate(From, "from", "Joined from must be a real date", "Joined from must be between 1 January 2000 and 31 December 2100", found);
        var to = ParseDate(To, "to", "Joined to must be a real date", "Joined to must be between 1 January 2000 and 31 December 2100", found);
        if (from is not null && to is not null && to < from)
        {
            found.Add(new FilterError("to", "Joined to must be the same as or after joined from"));
        }

        var orgType = ParseOrgType(found);
        var la = ParseLocalAuthority(found);
        var seen = ParseSeen(found);
        ValidateSearchLength(found);

        errors = found;
        if (found.Count > 0)
        {
            filter = new MailingListMemberFilter();
            return false;
        }

        filter = new MailingListMemberFilter
        {
            Status = status,
            Search = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim(),
            JoinedFrom = from,
            JoinedTo = to,
            OrganisationTypeId = orgType,
            LocalAuthority = la,
            SeenWithinDays = seen
        };
        return true;
    }

    /// <summary>Renders this query back to a query string, optionally overriding the page. Only
    /// non-default, non-blank values are emitted, in a fixed field order, so two equivalent filters
    /// always produce the same string and an unfiltered list produces an empty one.</summary>
    public string ToQueryString(int? page = null)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(Status) && !string.Equals(Status, "mailable", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"status={Uri.EscapeDataString(Status.Trim().ToLowerInvariant())}");
        }

        if (!string.IsNullOrWhiteSpace(Q)) parts.Add($"q={Uri.EscapeDataString(Q.Trim())}");
        if (!string.IsNullOrWhiteSpace(From)) parts.Add($"from={Uri.EscapeDataString(From.Trim())}");
        if (!string.IsNullOrWhiteSpace(To)) parts.Add($"to={Uri.EscapeDataString(To.Trim())}");
        if (!string.IsNullOrWhiteSpace(OrgType)) parts.Add($"orgType={Uri.EscapeDataString(OrgType.Trim())}");
        if (!string.IsNullOrWhiteSpace(La)) parts.Add($"la={Uri.EscapeDataString(La.Trim())}");
        if (!string.IsNullOrWhiteSpace(Seen)) parts.Add($"seen={Uri.EscapeDataString(Seen.Trim())}");
        if (page is { } p) parts.Add($"page={p.ToString(CultureInfo.InvariantCulture)}");

        return parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts);
    }

    // ── Field parsers ───────────────────────────────────────────────────────

    private MailingListMemberStatus ParseStatus(List<FilterError> errors)
    {
        if (string.IsNullOrWhiteSpace(Status)) return MailingListMemberStatus.Mailable;

        switch (Status.Trim().ToLowerInvariant())
        {
            case "mailable": return MailingListMemberStatus.Mailable;
            case "all": return MailingListMemberStatus.All;
            case "unconfirmed": return MailingListMemberStatus.Unconfirmed;
            case "suppressed": return MailingListMemberStatus.Suppressed;
            default:
                errors.Add(new FilterError("status", "Select a member status from the list"));
                return MailingListMemberStatus.Mailable;
        }
    }

    // A list only exists to hold recent-ish sign-ups, so a sane window is generous either side of
    // "ever" without reaching DateOnly's own min/max — those feed straight into AddDays(1) in the
    // service's upper-bound filter and would throw for a boundary an admin could otherwise type
    // into the URL.
    private static readonly DateOnly EarliestAllowedDate = new(2000, 1, 1);
    private static readonly DateOnly LatestAllowedDate = new(2100, 12, 31);

    private static DateOnly? ParseDate(
        string? value, string field, string notADateMessage, string outOfRangeMessage, List<FilterError> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            if (date < EarliestAllowedDate || date > LatestAllowedDate)
            {
                errors.Add(new FilterError(field, outOfRangeMessage));
                return null;
            }

            return date;
        }

        errors.Add(new FilterError(field, notADateMessage));
        return null;
    }

    private string? ParseOrgType(List<FilterError> errors)
    {
        if (string.IsNullOrWhiteSpace(OrgType)) return null;

        var value = OrgType.Trim();
        if (value.Length <= 20 && OrgTypePattern().IsMatch(value)) return value;

        errors.Add(new FilterError("orgType", "Select an organisation type from the list"));
        return null;
    }

    private string? ParseLocalAuthority(List<FilterError> errors)
    {
        if (string.IsNullOrWhiteSpace(La)) return null;

        var value = La.Trim();
        if (LocalAuthorityPattern().IsMatch(value)) return value;

        errors.Add(new FilterError("la", "Local authority must be a 3-digit number, for example 933"));
        return null;
    }

    // The search term is stored verbatim in the export audit payload (see
    // MailingListAdminService.RecordExportAsync), which has no retention policy of its own — so it
    // gets the same length ceiling as any other free-text field, rather than growing unbounded.
    private void ValidateSearchLength(List<FilterError> errors)
    {
        if (Q is { Length: > 200 })
        {
            errors.Add(new FilterError("q", "Search must be 200 characters or fewer"));
        }
    }

    private int? ParseSeen(List<FilterError> errors)
    {
        if (string.IsNullOrWhiteSpace(Seen)) return null;

        return Seen.Trim() switch
        {
            "7" => 7,
            "30" => 30,
            "90" => 90,
            "365" => 365,
            _ => Invalid(errors)
        };

        static int? Invalid(List<FilterError> errors)
        {
            errors.Add(new FilterError("seen", "Select a sign-in period from the list"));
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9]+$")]
    private static partial Regex OrgTypePattern();

    [GeneratedRegex(@"^\d{3}$")]
    private static partial Regex LocalAuthorityPattern();
}
