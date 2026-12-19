namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>List or search every subscriber, and read everything held about one address. Search
/// terms and results are not audited — see the module's audit design — only the acts of turning
/// emails off or on and erasing are.</summary>
public interface ISubscriberDirectory
{
    /// <summary>A blank term lists every address, ordered by email. A too-short term returns an empty page rather than an error — the search
    /// box's own validation handles the message.</summary>
    Task<SubscriberSearchPage> SearchAsync(
        string? term, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Reads every row sharing the address that <paramref name="id"/> belongs to, with the
    /// first page of the mailing lists and of the followed pages. Null when the id does not exist.</summary>
    Task<SubscriberPerson?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>As <see cref="GetPersonAsync(Guid, CancellationToken)"/>, with the given page of the
    /// mailing lists and of the followed pages. Each table is paged in the database. A page out of
    /// range shows the nearest page.</summary>
    Task<SubscriberPerson?> GetPersonAsync(
        Guid id, SubscriberPersonPaging paging, CancellationToken cancellationToken = default);

    /// <summary>Finds a subscriber id for each address that has one, so a page can link to the
    /// person page by id. Addresses are matched in normalised form; the keys of the result are
    /// the normalised addresses. Addresses with no subscriber are left out.</summary>
    Task<IReadOnlyDictionary<string, Guid>> FindIdsByAddressesAsync(
        IReadOnlyCollection<string> addresses, CancellationToken cancellationToken = default);
}
