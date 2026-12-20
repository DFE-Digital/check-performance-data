namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Lets an administrator take a person off a mailing list. The database ledger records each
/// removal as an event with the source "admin".
/// </summary>
public interface IMailingListMembershipAdminService
{
    /// <summary>Removes the memberships of the given subscriber rows from one list. Returns the
    /// number of memberships removed. Writes one audit entry when it removed any. The audit entry
    /// holds ids and counts only, never an address or a name.</summary>
    Task<int> RemoveAsync(
        Guid mailingListId, IReadOnlyCollection<Guid> subscriberIds, string actor,
        CancellationToken cancellationToken = default);
}
