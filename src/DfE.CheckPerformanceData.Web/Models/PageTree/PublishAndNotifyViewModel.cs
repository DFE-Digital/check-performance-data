using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.PageTree;

public sealed class PublishAndNotifyViewModel
{
    public required PublishAndNotifyPreview Preview { get; init; }

    /// <summary>Where "send me a copy" would go. The acting editor's own address, never a typed one.</summary>
    public required string YourEmail { get; init; }

    /// <summary>Set when a POST was refused. Null on the first render.</summary>
    public PublishAndNotifyResult? Failure { get; init; }
}
