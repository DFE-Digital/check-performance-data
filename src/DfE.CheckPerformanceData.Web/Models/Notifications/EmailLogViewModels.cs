using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class EmailLogIndexViewModel
{
    public required EmailLogPage Page { get; init; }

    /// <summary>The status filter as it appears in the query string; empty for every row.</summary>
    public required string Status { get; init; }

    /// <summary>The text searched for, trimmed; empty when there is no search.</summary>
    public string Search { get; init; } = "";

    public required int CurrentPage { get; init; }
    public required int TotalPages { get; init; }

    /// <summary>The subscriber id for each recipient address that has one, so a row can link to
    /// the person page by id. The address never goes in a URL.</summary>
    public IReadOnlyDictionary<string, Guid> SubscriberIds { get; init; } = new Dictionary<string, Guid>();

    public bool CanOpenSubscribers { get; init; }
    public bool CanOpenSends { get; init; }

    /// <summary>Whether the viewer may resend and delete. Without it the buttons are not shown.</summary>
    public bool CanManage { get; init; }
}

/// <summary>One row of the log, for its own page and for the delete confirmation. The status filter
/// and page are those of the list the admin came from, so going back — or resending or deleting,
/// which return to the list — keeps their place.</summary>
public sealed class EmailLogDetailViewModel
{
    public required EmailLogEntryView Entry { get; init; }
    public string Status { get; init; } = "";
    public string Search { get; init; } = "";
    public int CurrentPage { get; init; } = 1;

    /// <summary>What the "Resend of" row links to: null for a first send, otherwise the original
    /// when it still exists. <see cref="OriginalDeleted"/> says which.</summary>
    public EmailLogEntryView? Original { get; init; }
    public bool OriginalDeleted { get; init; }

    /// <summary>The subscriber for this recipient, when one exists.</summary>
    public Guid? SubscriberId { get; init; }

    public bool CanOpenSubscribers { get; init; }
    public bool CanOpenSends { get; init; }

    /// <summary>Whether the viewer may resend and delete. Without it the buttons are not shown.</summary>
    public bool CanManage { get; init; }

    public string ListUrl => EmailLogListQuery.ListUrl(EmailLogListQuery.ParseOutcome(Status), CurrentPage, Search);

    /// <summary>The same filter, search and page as a query string for links to this row's other pages.</summary>
    public string ReturnQuery => EmailLogListQuery.ReturnQuery(Status, CurrentPage, Search);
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

/// <summary>How a row of the log reads on screen.</summary>
public static class EmailLogDisplay
{
    /// <summary>Who caused the send, for display. An address is masked the way the send history
    /// masks it; no sender means the service sent it on its own.</summary>
    public static string SentByLabel(string? sentBy) =>
        string.IsNullOrWhiteSpace(sentBy) ? "Service (automatic)" : RecipientMask.MaskIdentity(sentBy)!;

    /// <summary>Whether the email reached the inbox, as far as GOV.UK Notify has told us. An email
    /// that did not go out has no delivery to report; one that did reads "Waiting" until the worker
    /// has looked it up.</summary>
    public static string DeliveryLabel(EmailLogOutcome outcome, string? deliveryStatus)
    {
        if (outcome != EmailLogOutcome.Sent) return "Not sent";
        if (string.IsNullOrEmpty(deliveryStatus)) return "Waiting";

        return deliveryStatus switch
        {
            NotifyDeliveryStatus.Delivered => "Delivered",
            NotifyDeliveryStatus.PermanentFailure => "Failed: address does not exist",
            NotifyDeliveryStatus.TemporaryFailure => "Failed: inbox not accepting",
            NotifyDeliveryStatus.TechnicalFailure => "Failed: technical problem",
            _ => "Unknown"
        };
    }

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

    /// <summary>What the email is, in words. A published template is sent as "Generic", so its
    /// client reference says more: a fixed word for a list confirmation or a test, a send id for a
    /// page-change email. Journey keys are type names, so they are split at their capitals;
    /// anything unrecognised is shown as it is stored.</summary>
    public static string TemplateLabel(string templateKey, string? clientReference = null)
    {
        if (templateKey == "Generic")
        {
            var byReference = clientReference switch
            {
                "list-signup-confirmation" => "Mailing list confirmation",
                "page-follow-confirmation" => "Page follow confirmation",
                "page-follow-welcome" => "Page follow welcome",
                "admin-test-email" => "Test email",
                "template-test-send" => "Template test",
                "page-change-preview" => "Preview",
                _ => SendIdOf(clientReference) is null ? null : "Page change"
            };
            if (byReference is not null) return byReference;
        }

        return templateKey switch
        {
            "Generic" => "Email template",
            "ListSignupConfirmation" => "Mailing list confirmation",
            "PageFollowConfirmation" => "Page follow confirmation",
            "DlqThreshold" => "Dead letter queue alert",
            _ => SplitWords(templateKey)
        };
    }

    /// <summary>The send a page-change email belongs to: its client reference is the send id.
    /// Null for any other reference.</summary>
    public static Guid? SendIdOf(string? clientReference) =>
        Guid.TryParse(clientReference, out var id) && id != Guid.Empty ? id : null;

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
