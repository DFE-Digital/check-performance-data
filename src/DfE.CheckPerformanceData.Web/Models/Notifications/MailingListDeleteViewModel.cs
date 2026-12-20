using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record MailingListDeleteViewModel
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required int TotalMembers { get; init; }

    /// <summary>The list's row version when the page loaded, posted back so a change made meanwhile is refused.</summary>
    public uint Version { get; init; }

    /// <summary>The count changed after the admin opened the page, so nothing was deleted.</summary>
    public bool CountChanged { get; init; }
}
