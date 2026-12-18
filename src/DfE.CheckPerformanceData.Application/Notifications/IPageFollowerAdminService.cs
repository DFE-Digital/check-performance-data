namespace DfE.CheckPerformanceData.Application.Notifications;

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
    /// <param name="expectedVersion">The value of <see cref="GetPageListVersionAsync"/> when the form loaded.
    /// When the list name changed since, the call throws <see cref="ConcurrencyConflictException"/>. Null skips the check.</param>
    Task<PageListNameResult> SetPageListNameAsync(
        Guid pageId, string? name, string actor, uint? expectedVersion = null,
        CancellationToken cancellationToken = default);

    /// <summary>A number that changes each time the page list name is saved or cleared. Zero when the page uses its default name.</summary>
    Task<uint> GetPageListVersionAsync(Guid pageId, CancellationToken cancellationToken = default);
}
