using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>A page and its follower list, as shown on the Pages detail screen.</summary>
public sealed record PageFollowerDetailViewModel
{
    public required PageFollowerPageInfo Page { get; init; }
    public required PageFollowersPartialModel Followers { get; init; }
    /// <summary>True when the admin may open the send history. The sends below are empty if not.</summary>
    public bool CanSeeSends { get; init; }
    /// <summary>The newest sends about this page.</summary>
    public IReadOnlyList<NotificationSendSummary> RecentSends { get; init; } = [];
    /// <summary>How many sends there are about this page, all told.</summary>
    public int TotalSends { get; init; }
}
