namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A list with its membership counts, for the admin index.</summary>
public sealed record MailingListSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>Whether joining this list asks for a first and last name.</summary>
    public NameCollection NameCollection { get; init; } = NameCollection.None;

    /// <summary>Members who can actually be emailed — confirmed and not suppressed.</summary>
    public required int ActiveMembers { get; init; }

    /// <summary>Members whose address has never been confirmed, so nothing may email them.</summary>
    public required int UnconfirmedMembers { get; init; }

    /// <summary>Every row on the list, whatever its status. The figure a member count must equal.</summary>
    public required int TotalMembers { get; init; }

    public required int JoinedLast7Days { get; init; }
    public required int JoinedLast30Days { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
}

/// <summary>One row of a membership listing or an export.</summary>
public sealed record MailingListMember
{
    public Guid SubscriberId { get; init; }
    public required string Email { get; init; }

    /// <summary>The name given when joining THIS list, if any. Not the sign-in name.</summary>
    public string? FirstName { get; init; }
    public string? LastName { get; init; }

    public string? DisplayName { get; init; }
    public string? OrganisationName { get; init; }
    public string? Ukprn { get; init; }
    public string? OrganisationUrn { get; init; }
    public string? Laestab { get; init; }
    public string? OrganisationTypeId { get; init; }
    public required DateTime JoinedAtUtc { get; init; }
    public DateTime? LastSeenAtUtc { get; init; }
    public required bool Confirmed { get; init; }
    public required bool Suppressed { get; init; }

    /// <summary>The page the person joined from, as a path with a leading slash. Null when the
    /// join did not come from a page, or the page no longer exists at all.</summary>
    public string? SourcePagePath { get; init; }
}

/// <summary>Which members a filter selects. Replaces a bare "mailable only" toggle so the same
/// question ("who is on this list?") can be asked with the answer either narrowed to a sending
/// audience or widened to everyone the row count on the index promises.</summary>
public enum MailingListMemberStatus
{
    /// <summary>Confirmed and not suppressed — the audience a sending tool could actually use.</summary>
    Mailable,

    /// <summary>Every row, whatever its state.</summary>
    All,
    Unconfirmed,
    Suppressed
}

/// <summary>Narrows a membership listing or export. Screen and export share this type, and both
/// build their query the same way, so the two can never disagree about which rows a filter means.</summary>
public sealed record MailingListMemberFilter
{
    public MailingListMemberStatus Status { get; init; } = MailingListMemberStatus.Mailable;

    /// <summary>Case-insensitive match against organisation name or address.</summary>
    public string? Search { get; init; }

    /// <summary>Inclusive UTC day. Compared against when the row joined the list.</summary>
    public DateOnly? JoinedFrom { get; init; }

    /// <summary>Inclusive UTC day.</summary>
    public DateOnly? JoinedTo { get; init; }

    /// <summary>Exact match against the GIAS establishment type code.</summary>
    public string? OrganisationTypeId { get; init; }

    /// <summary>A 3-digit local-authority code, matched against the first three characters of the
    /// digits-only LAESTAB.</summary>
    public string? LocalAuthority { get; init; }

    /// <summary>Signed in within the last N days. A row with no recorded sign-in never matches.</summary>
    public int? SeenWithinDays { get; init; }
}

/// <summary>One page of a filtered, ordered membership listing.</summary>
public sealed record MailingListMemberPage
{
    public required IReadOnlyList<MailingListMember> Members { get; init; }
    public required int Total { get; init; }
}

/// <summary>The organisation-type and local-authority values actually present among a list's
/// members, for populating the two segment filters as selects rather than free text.</summary>
public sealed record MailingListFilterOptions
{
    public required IReadOnlyList<string> OrganisationTypeIds { get; init; }
    public required IReadOnlyList<string> LocalAuthorities { get; init; }
}

/// <summary>What happened when an admin saved a mailing list. Saved is the default value.</summary>
public enum MailingListUpdateResult
{
    Saved = 0,
    NotFound,
    NameTaken
}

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

    Task<MailingListSummary?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Same lookup as <see cref="GetAsync"/>, by the stable key instead of the id. Keys are
    /// matched case-insensitively; null when no list has one.</summary>
    Task<MailingListSummary?> GetByKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>True when another list has this name, or a page's follower list has it. Mailing
    /// lists that are deleted do not count. <paramref name="excludeListId"/> is the list being
    /// renamed.</summary>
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
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens or closes a list. Closing keeps the members and the export and refuses new joins.
    /// </summary>
    Task SetActiveAsync(Guid id, bool isActive, string? userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hides a list rather than destroying it. The list row stays in the database for the record,
    /// but it disappears from every admin page, sign-up widget and preferences page, and its key
    /// stays taken so it cannot be reused. Its memberships are deleted, because they hold names
    /// and nothing sends to a deleted list. Writes an audit entry holding the name, key and member
    /// count, never an address. Does nothing for an unknown or already hidden list.
    /// </summary>
    Task DeleteAsync(Guid id, string? userId, CancellationToken cancellationToken = default);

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
