using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class NotificationSendsIndexViewModel
{
    public required NotificationSendPage Page { get; init; }
    public required int CurrentPage { get; init; }
    public required int TotalPages { get; init; }
    public required bool CanOpenPages { get; init; }
    public required bool CanOpenTemplates { get; init; }
    public bool CanOpenEmailLog { get; init; }
    public Guid? PageFilterId { get; init; }
    public IReadOnlyList<NotificationSendPageOption> PageOptions { get; init; } = [];
}

public sealed class NotificationSendDetailViewModel
{
    public required NotificationSendSummary Send { get; init; }
    public required NotificationRecipientPage Recipients { get; init; }
    public required RecipientStateFilter Filter { get; init; }
    public required int CurrentPage { get; init; }
    public required int TotalPages { get; init; }
    public required int PageSize { get; init; }
    public required bool CanStop { get; init; }

    /// <summary>The user may put the send's failed emails back in the queue, and there are some.</summary>
    public bool CanRetryFailed { get; init; }
    public required bool CanOpenPages { get; init; }
    public required bool CanOpenTemplates { get; init; }
    public bool CanOpenEmailLog { get; init; }
    public required bool CanOpenRules { get; init; }
    public required bool CanOpenSuppressions { get; init; }
    public Guid? PageFilterId { get; init; }

    /// <summary>The send history, still filtered to the page the admin came from.</summary>
    public string HistoryUrl => PageFilterId is { } id
        ? $"/admin/notifications/sends?pageId={id}"
        : "/admin/notifications/sends";
}

public sealed class NotificationSendStopViewModel
{
    public required NotificationSendSummary Send { get; init; }
}
