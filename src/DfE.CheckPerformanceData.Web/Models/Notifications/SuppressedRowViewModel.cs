using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SuppressedRowViewModel
{
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }
    public required string ReasonText { get; init; }
    public required DateTime SuppressedAtUtc { get; init; }
    public required bool SignedIn { get; init; }
}
