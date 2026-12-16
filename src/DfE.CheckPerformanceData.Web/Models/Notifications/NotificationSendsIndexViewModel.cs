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
