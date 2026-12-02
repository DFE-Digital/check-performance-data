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
    public required bool CanOpenPages { get; init; }
    public required bool CanOpenTemplates { get; init; }
    public bool CanOpenEmailLog { get; init; }
    public required bool CanOpenRules { get; init; }
    public required bool CanOpenSuppressions { get; init; }
}

public sealed class NotificationSendStopViewModel
{
    public required NotificationSendSummary Send { get; init; }
}
