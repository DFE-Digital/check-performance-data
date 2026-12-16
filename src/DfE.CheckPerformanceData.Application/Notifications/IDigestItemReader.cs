using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Reads the pages that one digest email reports.</summary>
public interface IDigestItemReader
{
    /// <summary>
    /// The changes held for one recipient row of a digest send. A change whose page is deleted or
    /// not published, or whose follow ended after the digest was gathered, is not returned.
    /// </summary>
    Task<IReadOnlyList<DigestPageItem>> GetAsync(Guid digestRecipientId, CancellationToken cancellationToken = default);
}
