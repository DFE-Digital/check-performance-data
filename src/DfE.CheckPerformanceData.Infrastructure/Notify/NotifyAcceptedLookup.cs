using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Asks GOV.UK Notify, through its list of notifications for one client reference, whether it
/// already holds an email for an address.
///
/// An outbox send uses its send id as the client reference on every email and every attempt. A
/// send holds one row for each address, so the reference and the address identify one row. The
/// lookup also finds an email that Notify accepted on any earlier attempt of that row.
///
/// Always uses the real status client. A mocked send never fails without an answer, so there is
/// nothing for the database-backed fake to report. A mocked channel sent nothing to Notify, so it
/// answers "not found" and a reclaimed row sends again as a mocked attempt. A live channel with no
/// key to read Notify with throws.
///
/// Registered per scope. The outbox opens one scope for each pass, so a pass reads each reference
/// once, however many of its rows need the answer. A failed read is not kept.
/// </summary>
public sealed class NotifyAcceptedLookup(
    INotifyRuntime runtime) : INotifyAcceptedLookup
{
    // Stops a reference that never ends from turning into an endless read. 200 pages is 50,000
    // emails, far more than one send holds.
    public const int MaxPages = 200;

    private readonly Dictionary<string, IReadOnlyList<NotifyMessageStatus>> _read = new(StringComparer.Ordinal);

    public async Task<NotifyAcceptedMessage?> FindAcceptedAsync(
        string clientReference, string email, CancellationToken cancellationToken = default)
    {
        if (!_read.TryGetValue(clientReference, out var messages))
        {
            messages = await ReadAllAsync(clientReference, cancellationToken);
            _read[clientReference] = messages;
        }

        // Newest first, as Notify lists them. A technical failure is a message Notify did not send.
        var match = messages.FirstOrDefault(m =>
            m.Status != NotifyDeliveryStatus.TechnicalFailure
            && m.EmailAddress is { } address
            && string.Equals(address.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase));

        return match is null ? null : new NotifyAcceptedMessage(match.Id, match.Status, match.Body);
    }

    // "Not found" is true only when every page was read. Anything less throws.
    private async Task<IReadOnlyList<NotifyMessageStatus>> ReadAllAsync(
        string clientReference, CancellationToken cancellationToken)
    {
        var channel = await runtime.GetChannelAsync(NotifyChannelPurpose.Status, cancellationToken);
        if (channel.IsMocked) return [];

        var client = channel.StatusClient ?? throw new NotifyStatusUnavailableException();

        var all = new List<NotifyMessageStatus>();
        string? olderThanId = null;

        for (var pages = 0; pages < MaxPages; pages++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            NotifyStatusPage page;
            try
            {
                page = await client.GetEmailStatusesByReferenceAsync(clientReference, olderThanId, cancellationToken);
            }
            catch (Exception ex) when (IsKeyRejected(ex))
            {
                throw new NotifyKeyRejectedException(ex);
            }
            all.AddRange(page.Messages);

            if (page.Messages.Count == 0 || !page.HasMore) return all;

            var next = page.Messages[^1].Id;
            if (next == olderThanId)
            {
                throw new InvalidOperationException("GOV.UK Notify returned the same page of notifications again.");
            }

            olderThanId = next;
        }

        throw new InvalidOperationException(
            $"GOV.UK Notify still had more notifications after {MaxPages} pages.");
    }

    // A 403, or an auth failure before the call: the key is refused, the same as on a send.
    private static bool IsKeyRejected(Exception ex) =>
        NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex)
        || (ex is global::Notify.Exceptions.NotifyClientException client
            && EmailLogRecording.StatusCodeOf(client.Message) is 403);
}
