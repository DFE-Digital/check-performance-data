using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// The Subscribers tab of the page editor. Every editor sees <see cref="Count"/>; only a user who
/// holds both the page-followers and the subscribers sections gets <see cref="Followers"/>.
/// </summary>
public sealed record PageFollowersTabModel
{
    public required Guid PageId { get; init; }
    public int Count { get; init; }
    public bool CanSeeFollowers { get; init; }
    public PageFollowersPartialModel? Followers { get; init; }

    /// <summary>The name of the page's follower list, shown to every editor.</summary>
    public PageListName? ListName { get; init; }

    /// <summary>The key under which the page editor puts <see cref="ListName"/> for the widget editors.</summary>
    public const string ListNameViewDataKey = "PageFollowerListName";

    /// <summary>The tab's label: the count in brackets, but only when someone follows the page.</summary>
    public string Label => Count > 0 ? $"Subscribers ({Count})" : "Subscribers";
}
