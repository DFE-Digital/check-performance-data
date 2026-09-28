using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Controllers.ViewModels;

// Backs both renderings of NotifyStatusViewComponent. ServiceLine only reads IsLive and
// ServiceLabel; Banner also reads Reasons and CanManageSettings.
public sealed class NotifyStatusViewModel
{
    public required bool IsLive { get; init; }
    public required string ServiceLabel { get; init; }
    public required IReadOnlyList<NotifyMockReason> Reasons { get; init; }

    /// <summary>Whether the current user holds notification-settings, and so should see the
    /// "…" change link inside each reason's body.</summary>
    public required bool CanManageSettings { get; init; }
}
