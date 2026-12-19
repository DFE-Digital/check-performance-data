using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// The email log's status filter and the list URLs built from it. Only the known filter values and
/// a positive page number ever make it into a URL, so a status or page posted back from a form
/// can be used to build a redirect without it being able to point anywhere else.
/// </summary>
public static class EmailLogListQuery
{
    public const string BasePath = "/admin/notifications/email-log";

    public static readonly IReadOnlyList<(string Value, string Label)> Filters =
    [
        ("", "All"), ("not-sent", "Not sent"), ("failed", "Failed"), ("sent", "Sent")
    ];

    public static EmailLogOutcome? ParseOutcome(string? status) => status switch
    {
        "not-sent" => EmailLogOutcome.NotSent,
        "failed" => EmailLogOutcome.Failed,
        "sent" => EmailLogOutcome.Sent,
        _ => null
    };

    public static string ToStatus(EmailLogOutcome? outcome) => outcome switch
    {
        EmailLogOutcome.NotSent => "not-sent",
        EmailLogOutcome.Failed => "failed",
        EmailLogOutcome.Sent => "sent",
        _ => ""
    };

    public static int ParsePage(string? value) =>
        int.TryParse(value, out var parsed) && parsed > 0 ? parsed : 1;

    /// <summary>The search text trimmed; blank or missing is empty (no search).</summary>
    public static string NormaliseSearch(string? search) => search?.Trim() ?? "";

    /// <summary>"?status=…&amp;q=…&amp;page=…" for the known filter, a search and a page past the
    /// first; empty when all are the default.</summary>
    public static string ReturnQuery(string? status, int page, string? search = null)
    {
        var url = ListUrl(ParseOutcome(status), page, search);
        var query = url.IndexOf('?');
        return query < 0 ? "" : url[query..];
    }

    /// <summary>The list URL for this filter, search and page, leaving out whichever is the default.</summary>
    public static string ListUrl(string? status, string? page, string? search = null) =>
        ListUrl(ParseOutcome(status), ParsePage(page), search);

    public static string ListUrl(EmailLogOutcome? outcome, int page, string? search = null)
    {
        var parts = new List<string>();
        var status = ToStatus(outcome);
        var q = NormaliseSearch(search);
        if (status.Length > 0) parts.Add($"status={status}");
        if (q.Length > 0) parts.Add($"q={Uri.EscapeDataString(q)}");
        if (page > 1) parts.Add($"page={page}");
        return parts.Count == 0 ? BasePath : $"{BasePath}?{string.Join('&', parts)}";
    }
}
