using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Reads the words of a list welcome at send time.</summary>
public interface IListWelcomeDetailsReader
{
    /// <summary>
    /// The list name and the names stored on the membership of the address. Null when the list is
    /// deleted or no membership remains.
    /// </summary>
    Task<ListWelcomeDetails?> GetAsync(
        Guid mailingListId, Guid subscriberId, CancellationToken cancellationToken = default);
}
