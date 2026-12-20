namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The read side of subscriptions: what a page render needs to decide which label a subscribe
/// control shows. Separate from the write side because this is called on every content-page render
/// that carries the widget, so its cost and its caching are a different problem from a subscribe
/// POST that happens once.
/// </summary>
public interface ISubscriptionReader
{
    /// <summary>
    /// Whether this DfE Sign-in subject currently follows this page. False for an unknown subject,
    /// which is the common case — most signed-in visitors have no subscriber row at all.
    /// </summary>
    Task<bool> IsFollowingPageAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>Whether this DfE Sign-in subject is already a member of this list.</summary>
    Task<bool> IsOnListAsync(string userSub, Guid mailingListId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The list an editor named in a widget's <c>listKey</c> prop, or null when no such list exists.
    /// A widget naming a list nobody created must render nothing rather than 500 a public page.
    /// </summary>
    Task<MailingListDto?> GetListByKeyAsync(string listKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many people follow this page. Drives the "Publish and notify N subscribers" label and the
    /// watcher count in the page editor.
    /// </summary>
    Task<int> CountPageFollowersAsync(Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many people follow each of these pages, from one grouped query. Every requested id has an
    /// entry, with 0 for a page nobody follows. Counts one per follow, as the single-page overload does.
    /// An empty list returns an empty map without touching the database.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountPageFollowersAsync(
        IReadOnlyCollection<Guid> pageNodeIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every open list an editor could point a subscribe widget at, ordered by name. Editors hold
    /// <c>content-pages</c> rather than <c>mailing-lists</c>, and a list's name is not sensitive, so
    /// this is offered without the mailing-lists grant.
    /// </summary>
    Task<IReadOnlyList<MailingListDto>> GetListsForEditorAsync(CancellationToken cancellationToken = default);
}
