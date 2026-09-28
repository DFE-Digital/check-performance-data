using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.PageTree;

public sealed class PublishAndNotifyViewModel
{
    public required PublishAndNotifyPreview Preview { get; init; }

    /// <summary>Where "send me a copy" would go. The acting editor's own address, never a typed one.</summary>
    public required string YourEmail { get; init; }

    /// <summary>Set when a POST was refused. Null on the first render.</summary>
    public PublishAndNotifyResult? Failure { get; init; }

    /// <summary>True when the outbox is currently holding rather than sending — page-change
    /// emails wait rather than go out — so the confirmation page can warn the editor before they
    /// approve a send that will not actually leave the queue yet.</summary>
    public bool SendingHeld { get; init; }

    /// <summary>Whether the current user holds notification-settings, so the SendingHeld warning
    /// can link to the page that changes it rather than showing a dead link to someone who can
    /// only send, not configure.</summary>
    public bool CanManageNotifySettings { get; init; }
}
