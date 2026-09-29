namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Counts shown on the erase confirmation page, before anything is deleted.</summary>
public sealed record ErasurePreview(
    string Email, int AccountCount, int ListCount, int PageCount, int SentEmailCount);

public enum ErasureResult
{
    NotFound,
    Erased
}

/// <summary>
/// Erases every trace of one email address on request: every subscriber row sharing it, their
/// mailing-list and page subscriptions, and their confirmation/unsubscribe tokens. Send history is
/// kept, anonymised — see the recipient FK's ON DELETE SET NULL — so statistics and delivery
/// outcomes survive the person who received them.
/// </summary>
public interface ISubscriberErasureService
{
    /// <summary>Null when the id does not exist.</summary>
    Task<ErasurePreview?> PreviewAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// <paramref name="keepBlocked"/> true inserts one fresh, bare, suppressed row afterwards so
    /// the address is never emailed again; false forgets the address completely, and a later
    /// sign-up is treated as a new person.
    /// </summary>
    Task<ErasureResult> EraseAsync(
        Guid id, bool keepBlocked, string? userId, CancellationToken cancellationToken = default);
}
