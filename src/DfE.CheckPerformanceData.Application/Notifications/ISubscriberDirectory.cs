namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Search readiness of an address, for the results table's status tag.</summary>
public enum SubscriberStatus
{
    CanBeEmailed,
    Unconfirmed,
    Suppressed
}

/// <summary>One address found by a search — every subscriber row sharing it, collapsed into one
/// line. <see cref="FirstId"/> is the lowest id sharing the address, used to link to the person
/// page (any row with that address routes to the same read). <see cref="Organisations"/> holds the
/// DfE Sign-in organisation names on those rows.</summary>
public sealed record SubscriberSearchRow(
    Guid FirstId,
    string Email,
    IReadOnlyList<string> Names,
    int ListCount,
    int PageCount,
    SubscriberStatus Status,
    string? SuppressionReason,
    IReadOnlyList<string> Organisations);

public sealed record SubscriberSearchPage(IReadOnlyList<SubscriberSearchRow> Rows, int Total);

/// <summary>One subscriber row on the person page — a DfE Sign-in account, an anonymous sign-up,
/// or a bare row kept only to block re-subscription.</summary>
public sealed record SubscriberAccountRow(
    Guid Id,
    bool SignedIn,
    bool Blocked,
    DateTime? ConfirmedAtUtc,
    DateTime CreatedAtUtc,
    DateTime? LastSeenAtUtc,
    string? DisplayName,
    string? OrganisationName,
    string? Ukprn,
    string? OrganisationUrn,
    string? OrganisationLaestab,
    string? OrganisationTypeId);

/// <summary>One mailing list membership. <paramref name="MailingListId"/> and <paramref name="ListKey"/>
/// let the page link to the list and remove the membership.</summary>
public sealed record SubscriberListRow(
    string ListName, string? FirstName, string? LastName, DateTime JoinedAtUtc, Guid MailingListId, string ListKey);

public sealed record SubscriberPageRow(
    string PageTitle, Guid PageId, DateTime FollowedSinceUtc, bool PageDeleted,
    string? FirstName = null, string? LastName = null);

/// <summary>One row of the email log for the address. <paramref name="Id"/> is the log entry id.</summary>
public sealed record SubscriberRecentEmailRow(
    Guid Id, DateTime CreatedAtUtc, string Subject, string TemplateKey, EmailLogOutcome Outcome,
    string? ClientReference = null);

/// <summary>Everything the person page shows about one address, gathered across every subscriber
/// row that shares it.</summary>
public sealed record SubscriberPerson(
    string Email,
    IReadOnlyList<SubscriberAccountRow> Accounts,
    IReadOnlyList<SubscriberListRow> Lists,
    IReadOnlyList<SubscriberPageRow> Pages,
    IReadOnlyList<SubscriberRecentEmailRow> RecentEmails,
    SubscriberStatus Status,
    string? SuppressionReason,
    DateTime? SuppressedAtUtc,
    int LiveTokenCount);

/// <summary>List or search every subscriber, and read everything held about one address. Search
/// terms and results are not audited — see the module's audit design — only the acts of turning
/// emails off or on and erasing are.</summary>
public interface ISubscriberDirectory
{
    /// <summary>A blank term lists every address, ordered by email. A too-short term returns an empty page rather than an error — the search
    /// box's own validation handles the message.</summary>
    Task<SubscriberSearchPage> SearchAsync(
        string? term, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Reads every row sharing the address that <paramref name="id"/> belongs to. Null
    /// when the id does not exist.</summary>
    Task<SubscriberPerson?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Finds a subscriber id for each address that has one, so a page can link to the
    /// person page by id. Addresses are matched in normalised form; the keys of the result are
    /// the normalised addresses. Addresses with no subscriber are left out.</summary>
    Task<IReadOnlyDictionary<string, Guid>> FindIdsByAddressesAsync(
        IReadOnlyCollection<string> addresses, CancellationToken cancellationToken = default);
}
