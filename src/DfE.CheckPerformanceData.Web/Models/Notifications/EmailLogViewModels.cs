using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class EmailLogIndexViewModel
{
    public required EmailLogPage Page { get; init; }

    /// <summary>The status filter as it appears in the query string; empty for every row.</summary>
    public required string Status { get; init; }

    public required int CurrentPage { get; init; }
    public required int TotalPages { get; init; }
}

/// <summary>One row of the log, for its own page and for the delete confirmation. The status filter
/// and page are those of the list the admin came from, so going back — or resending or deleting,
/// which return to the list — keeps their place.</summary>
public sealed class EmailLogDetailViewModel
{
    public required EmailLogEntryView Entry { get; init; }
    public string Status { get; init; } = "";
    public int CurrentPage { get; init; } = 1;

    public string ListUrl => EmailLogListQuery.ListUrl(EmailLogListQuery.ParseOutcome(Status), CurrentPage);

    /// <summary>The same filter and page as a query string for links to this row's other pages.</summary>
    public string ReturnQuery => EmailLogListQuery.ReturnQuery(Status, CurrentPage);
}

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

    /// <summary>"?status=…&amp;page=…" for the known filter and a page past the first; empty when
    /// both are the default.</summary>
    public static string ReturnQuery(string? status, int page)
    {
        var url = ListUrl(ParseOutcome(status), page);
        var query = url.IndexOf('?');
        return query < 0 ? "" : url[query..];
    }

    /// <summary>The list URL for this filter and page, leaving out whichever is the default.</summary>
    public static string ListUrl(string? status, string? page) =>
        ListUrl(ParseOutcome(status), ParsePage(page));

    public static string ListUrl(EmailLogOutcome? outcome, int page)
    {
        var parts = new List<string>();
        var status = ToStatus(outcome);
        if (status.Length > 0) parts.Add($"status={status}");
        if (page > 1) parts.Add($"page={page}");
        return parts.Count == 0 ? BasePath : $"{BasePath}?{string.Join('&', parts)}";
    }
}

/// <summary>How a row of the log reads on screen.</summary>
public static class EmailLogDisplay
{
    public static string StatusLabel(EmailLogOutcome outcome) => outcome switch
    {
        EmailLogOutcome.Sent => "Sent",
        EmailLogOutcome.NotSent => "Not sent",
        _ => "Failed"
    };

    public static string StatusTagModifier(EmailLogOutcome outcome) => outcome switch
    {
        EmailLogOutcome.Sent => "govuk-tag--green",
        EmailLogOutcome.NotSent => "govuk-tag--grey",
        _ => "govuk-tag--red"
    };

    public static string SourceLabel(EmailLogSource source) => source switch
    {
        EmailLogSource.Journey => "Journey email",
        _ => "Notifications email"
    };

    /// <summary>The template key in words. Journey keys are type names, so they are split at
    /// their capitals; anything unrecognised is shown as it is stored.</summary>
    public static string TemplateLabel(string templateKey) => templateKey switch
    {
        "Generic" => "Email template",
        "ListSignupConfirmation" => "Mailing list confirmation",
        "DlqThreshold" => "Dead letter queue alert",
        _ => SplitWords(templateKey)
    };

    private static string SplitWords(string key)
    {
        if (string.IsNullOrEmpty(key)) return key;
        var builder = new System.Text.StringBuilder(key.Length + 8);
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(key[i - 1]))
            {
                builder.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }

    /// <summary>A generic email's subject and body are shown as the email itself, so they are
    /// left out of the personalisation list on its page.</summary>
    public static bool IsGeneric(EmailLogEntryView entry) => entry.TemplateKey == "Generic";
}
