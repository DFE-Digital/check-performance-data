using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SubscriberSuppressionActionViewModel
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public string? SuppressionReason { get; init; }

    /// <summary>True when one of the address's rows was left by an erasure request that chose to
    /// keep it blocked — turning emails back on is refused for as long as this is true.</summary>
    public bool Blocked { get; init; }

    /// <summary>Set when the address changed after the operator opened the page; the page is
    /// re-shown with the current address and nothing was written.</summary>
    public string? ChangedNotice { get; init; }
}
