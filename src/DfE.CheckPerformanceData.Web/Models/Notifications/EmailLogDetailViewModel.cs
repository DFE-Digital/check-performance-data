using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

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
