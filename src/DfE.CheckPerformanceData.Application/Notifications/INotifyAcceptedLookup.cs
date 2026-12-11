namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>An email that GOV.UK Notify accepted, as Notify reports it now.</summary>
public sealed record NotifyAcceptedMessage(string Id, string Status);

/// <summary>
/// Asks GOV.UK Notify whether it already accepted an email, before the outbox sends it again
/// after a failure that gave no clear answer (a timeout, a network error or a 5xx).
/// </summary>
public interface INotifyAcceptedLookup
{
    /// <summary>
    /// Finds the email that Notify holds under <paramref name="clientReference"/> for
    /// <paramref name="email"/>. Returns null only when Notify answered for the whole reference and
    /// has no such email. A message with a technical failure does not count: Notify did not send
    /// it. Throws when Notify cannot answer, or cannot answer for the whole reference.
    /// </summary>
    Task<NotifyAcceptedMessage?> FindAcceptedAsync(
        string clientReference, string email, CancellationToken cancellationToken = default);
}
