using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The local stand-in for GOV.UK Notify's delivery-status API, used whenever the fake email client
// is selected. Database-backed and stateless — it reads our own recipient rows rather than
// remembering anything about how the send side was faked, so it survives a worker restart and does
// not care that the fake send client mints a fresh, meaningless message id.
//
// The first two addresses deliberately match GOV.UK Notify's own test-key simulator exactly, so the
// same local recipe works unchanged against a real test API key.
public sealed class FakeNotifyDeliveryStatusClient : INotifyDeliveryStatusClient
{
    private const int PageSize = 250;

    private const string PermanentFailureAddress = "perm-fail@simulator.notify";
    private const string TemporaryFailureAddress = "temp-fail@simulator.notify";

    // Notify has no simulator address for a technical failure — this one is fake-only, for
    // exercising the re-queue path locally.
    private const string TechnicalFailureAddress = "technical-fail@simulator.notify";

    private readonly IPortalDbContext _dbContext;

    public FakeNotifyDeliveryStatusClient(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
        string reference, string? olderThanId, CancellationToken cancellationToken = default)
    {
        // Every real reference this reconciler ever polls is a send id; anything else (a
        // confirmation or preview reference, or simply garbage) has nothing to page through.
        if (!Guid.TryParse(reference, out var sendId)) return new NotifyStatusPage([], false);

        // Mocked rows only: a send whose rows are genuinely real never belongs in this simulator,
        // and a mixed send (only possible if a key was added or removed on a UseFake host
        // partway through it) must not have its real rows reported as delivered by a fake that
        // never actually sent them — see RoutingNotifyDeliveryStatusClient.
        var rows = await _dbContext.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.NotifyMessageId != null && r.Mocked)
            .Select(r => new
            {
                r.NotifyMessageId, r.SentAtUtc,
                Email = r.Subscriber != null ? r.Subscriber.EmailNormalised : null
            })
            .ToListAsync(cancellationToken);

        // Newest first, exactly like Notify's own ordering, so the reconciler's paging logic (which
        // walks olderThanId forward) behaves the same against both.
        var ordered = rows
            .OrderByDescending(r => r.SentAtUtc)
            .ThenByDescending(r => r.NotifyMessageId, StringComparer.Ordinal)
            .ToList();

        if (olderThanId is not null)
        {
            var cursor = ordered.FindIndex(r => r.NotifyMessageId == olderThanId);
            ordered = cursor >= 0 ? ordered.Skip(cursor + 1).ToList() : [];
        }

        var page = ordered.Take(PageSize).ToList();
        var hasMore = page.Count == PageSize && ordered.Count > PageSize;

        var messages = page
            .Select(r => new NotifyMessageStatus(
                r.NotifyMessageId!, StatusFor(r.Email), r.SentAtUtc?.AddSeconds(1)))
            .ToList();

        return new NotifyStatusPage(messages, hasMore);
    }

    // A row an erasure anonymised keeps its Mocked flag and message id but has no subscriber, so
    // its address is null here. Falling through to the default outcome (Delivered) is deliberate:
    // there is nothing left to simulate a failure against, and the row already carries a terminal
    // Sent status from before it was anonymised.
    private static string StatusFor(string? email) => email switch
    {
        PermanentFailureAddress => NotifyDeliveryStatus.PermanentFailure,
        TemporaryFailureAddress => NotifyDeliveryStatus.TemporaryFailure,
        TechnicalFailureAddress => NotifyDeliveryStatus.TechnicalFailure,
        _ => NotifyDeliveryStatus.Delivered
    };

    // Reads our own email log: the address the message went to decides the outcome, the same way as
    // for a send. An id the log does not hold is unknown here, as it would be to Notify.
    public async Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
        string notifyId, CancellationToken cancellationToken = default)
    {
        var row = await _dbContext.EmailLogEntries
            .Where(e => e.NotifyMessageId == notifyId)
            .Select(e => new { e.Recipient, e.CreatedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new NotifyMessageStatus(notifyId, StatusFor(row.Recipient), row.CreatedAtUtc.AddSeconds(1));
    }
}
