namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Managing the lists and getting the membership out.
///
/// The service collects the lists; it does not send to them — that was explicitly out of scope, so
/// there is no composer and no bulk send here. Export is the hand-off, which makes the CSV the
/// product rather than a convenience, and makes its safety this feature's main risk.
/// </summary>
public interface IMailingListAdminService
{
    Task<IReadOnlyList<MailingListSummary>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>One page of the list index. Closed lists are left out unless <paramref name="includeClosed"/>.
    /// <paramref name="query"/> matches the name or the key, ignoring case. Ordered by name, then key.
    /// A page out of range shows the nearest page.</summary>
    Task<MailingListIndexResult> GetIndexAsync(
        string? query, bool includeClosed, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>The file name for an export of this list, with the time the service takes it at.</summary>
    string ExportFileName(string key);

    Task<MailingListSummary?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Same lookup as <see cref="GetAsync"/>, by the stable key instead of the id. Keys are
    /// matched case-insensitively; null when no list has one.</summary>
    Task<MailingListSummary?> GetByKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>True when another list has this name, or a page's follower list has it. Mailing
    /// lists that are deleted do not count. <paramref name="excludeListId"/> is the list being
    /// renamed.</summary>
    /// <summary>The errors in a list name and description, in form-field terms. Create and update
    /// refuse the same input, so a form can show them before it saves.</summary>
    IReadOnlyList<TemplateValidationError> ValidateDetails(string? name, string? description);

    Task<bool> IsNameTakenAsync(string name, Guid? excludeListId = null, CancellationToken cancellationToken = default);

    /// <summary>Creates a list. Returns null when the key or the name is already taken.</summary>
    Task<Guid?> CreateAsync(
        string key, string name, string? description, string? userId,
        NameCollection nameCollection = NameCollection.None,
        CancellationToken cancellationToken = default);

    /// <summary>Renames or re-describes a list, and sets whether it collects names. The key is
    /// immutable — widgets point at it. Changing the setting never touches names already given.
    /// A new name that another list has is refused. An unchanged name is always kept.</summary>
    Task<MailingListUpdateResult> UpdateAsync(
        Guid id, string name, string? description, string? userId,
        NameCollection nameCollection = NameCollection.None,
        uint? expectedVersion = null, CancellationToken cancellationToken = default);

    /// <summary>The row version of a list. Pass it back to <see cref="UpdateAsync"/> so a save refuses when the list changed since the form loaded. Zero when the list does not exist.</summary>
    Task<uint> GetRowVersionAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens or closes a list. Closing keeps the members and the export and refuses new joins.
    /// </summary>
    /// <remarks>With <paramref name="expectedVersion"/> set, a list that changed since the page loaded is refused
    /// with <see cref="ConcurrencyConflictException"/> and nothing changes.</remarks>
    Task SetActiveAsync(
        Guid id, bool isActive, string? userId, uint? expectedVersion = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Hides a list rather than destroying it. The list row stays in the database for the record,
    /// but it disappears from every admin page, sign-up widget and preferences page, and its key
    /// stays taken so it cannot be reused. Its memberships are deleted, because they hold names
    /// and nothing sends to a deleted list. Writes an audit entry holding the name, key and member
    /// count, never an address. Does nothing for an unknown or already hidden list. With
    /// <paramref name="expectedVersion"/> set, a list that changed since the page loaded is refused with
    /// <see cref="ConcurrencyConflictException"/> and nothing is deleted.
    /// </summary>
    Task DeleteAsync(
        Guid id, string? userId, uint? expectedVersion = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MailingListMember>> GetMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default);

    /// <summary>One page of a filtered, newest-joiner-first membership listing.</summary>
    Task<MailingListMemberPage> GetMembersPageAsync(
        Guid id, MailingListMemberFilter filter, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>The same filtered, ordered rows as <see cref="GetMembersPageAsync"/>, unpaged and
    /// streamed, for an export that must never disagree with what the screen showed.</summary>
    IAsyncEnumerable<MailingListMember> StreamMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default);

    /// <summary>The organisation-type and local-authority values present among this list's members,
    /// for the filter selects.</summary>
    Task<MailingListFilterOptions> GetFilterOptionsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The membership as CSV bytes, ready to stream as a download.</summary>
    Task<byte[]> ExportCsvAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the rows the filter selects and records the export as an audit entry — key, filters
    /// and row count, never a member address — before any byte of the file leaves the service.
    /// Returns the row count so the caller can name the download without a second query.
    /// </summary>
    Task<int> RecordExportAsync(
        Guid id, MailingListMemberFilter filter, string? userId, CancellationToken cancellationToken = default);
}
