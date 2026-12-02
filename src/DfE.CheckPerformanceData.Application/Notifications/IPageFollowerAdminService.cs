namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page that has followers, as listed on the admin Pages screen.</summary>
public sealed record PageFollowerPageRow(
    Guid PageId, string Title, string? Path, int FollowerCount, bool PageDeleted);

/// <summary>The page a follower list belongs to. <see cref="Path"/> is null only for a page whose row has gone.</summary>
public sealed record PageFollowerPageInfo(
    Guid PageId, string Title, string? Path, bool PageDeleted, int FollowerCount);

/// <summary>One follower of one page. The address is shown to admins who hold the subscriber-data
/// section. <see cref="SignedIn"/> is false for a follower who confirmed their address by email and
/// has no DfE Sign-in account; their <see cref="DisplayName"/> is the name they gave, if any.</summary>
public sealed record PageFollowerRow(
    Guid SubscriberId, string Email, string? DisplayName, DateTime FollowedSinceUtc, bool SignedIn = true);

/// <summary>One page of results plus the count across every page.</summary>
public sealed record AdminPagedResult<T>(IReadOnlyList<T> Items, int Total);

/// <summary>
/// Admin-side view of who follows which page, and removing followers. Reads are for the Pages screen
/// and the editor's Subscribers tab; the follower count agrees with
/// <see cref="ISubscriptionReader.CountPageFollowersAsync"/> (one per page_subscriptions row).
/// </summary>
public interface IPageFollowerAdminService
{
    /// <summary>Pages with at least one follower, deleted pages included, ordered by title. The
    /// filter is a case-insensitive "contains" on the title.</summary>
    Task<AdminPagedResult<PageFollowerPageRow>> ListPagesAsync(
        string? filter, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>The page and its follower count, or null when no such page exists.</summary>
    Task<PageFollowerPageInfo?> GetPageAsync(Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>Followers of one page ordered by address. The filter matches the address or display
    /// name, case-insensitively.</summary>
    Task<AdminPagedResult<PageFollowerRow>> GetFollowersAsync(
        Guid pageId, string? filter, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Stops the given subscribers following the page. Ids that are not following are
    /// ignored. Records the removals with the admin source and one audit entry (ids and counts, never
    /// addresses). Returns how many were removed.</summary>
    Task<int> UnsubscribeAsync(
        Guid pageId, IReadOnlyCollection<Guid> subscriberIds, string actor,
        CancellationToken cancellationToken = default);

    /// <summary>The name of the page's follower list: the name an admin gave it, or the default
    /// "Changes to &lt;title&gt;". The default gets the page path when another list already has
    /// that name. Null when no such page exists.</summary>
    Task<PageListName?> GetPageListNameAsync(Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>Gives the page's follower list a name. A blank name goes back to the default. A name
    /// that another list has, or will have by default, is refused. Writes one audit entry with the
    /// old and new name.</summary>
    Task<PageListNameResult> SetPageListNameAsync(
        Guid pageId, string? name, string actor, CancellationToken cancellationToken = default);
}
