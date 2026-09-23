namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A list with its membership counts, for the admin index.</summary>
public sealed record MailingListSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>Members who can actually be emailed — confirmed and not suppressed.</summary>
    public required int ActiveMembers { get; init; }

    /// <summary>Members whose address has never been confirmed, so nothing may email them.</summary>
    public required int UnconfirmedMembers { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
}

/// <summary>One row of a membership listing or an export.</summary>
public sealed record MailingListMember
{
    public required string Email { get; init; }
    public string? DisplayName { get; init; }
    public string? OrganisationName { get; init; }
    public string? Ukprn { get; init; }
    public required DateTime JoinedAtUtc { get; init; }
    public required bool Confirmed { get; init; }
    public required bool Suppressed { get; init; }
}

/// <summary>Narrows a membership listing or export.</summary>
public sealed record MailingListMemberFilter
{
    /// <summary>Exclude unconfirmed and suppressed rows. What an export for sending wants.</summary>
    public bool OnlyMailable { get; init; } = true;

    /// <summary>Case-insensitive match against organisation name or address.</summary>
    public string? Search { get; init; }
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

    /// <summary>Creates a list. Returns null when the key is already taken.</summary>
    Task<Guid?> CreateAsync(
        string key, string name, string? description, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>Renames or re-describes a list. The key is immutable — widgets point at it.</summary>
    Task UpdateAsync(
        Guid id, string name, string? description, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens or closes a list. Closing keeps the members and the export and refuses new joins;
    /// there is deliberately no delete, because deleting would destroy the record of who asked to
    /// be on it.
    /// </summary>
    Task SetActiveAsync(Guid id, bool isActive, string? userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MailingListMember>> GetMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default);

    /// <summary>The membership as CSV bytes, ready to stream as a download.</summary>
    Task<byte[]> ExportCsvAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default);
}
