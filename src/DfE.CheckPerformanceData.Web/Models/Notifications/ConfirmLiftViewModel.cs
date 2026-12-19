using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record ConfirmLiftViewModel
{
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }
    public required string ReasonText { get; init; }
    public required DateTime SuppressedAtUtc { get; init; }
}
