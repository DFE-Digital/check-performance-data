using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Routes delivery-status polling for one send by whether its own rows were mocked, not by the
/// mode in effect right now — the two can disagree if a key was added or removed on a UseFake
/// host partway through a send.
///
/// A send whose sent rows are all mocked is resolved by the database-backed fake, which filters to
/// mocked rows itself. Otherwise the real client is used, from INotifyRuntime's Status
/// channel — which ignores the sending switch, because a status poll sends nothing. With no key
/// currently available to poll real rows with, this throws NotifyStatusUnavailableException
/// rather than silently reporting nothing: the reconciler's own per-send catch already leaves a
/// send that throws due for the next pass. A send whose rows are genuinely mixed (only possible
/// on a UseFake host, mid-send) routes to the real client; its mocked rows end
/// unknown-after-retention once Notify has no record of them, which is an accepted edge case.
/// </summary>
public sealed class RoutingNotifyDeliveryStatusClient : INotifyDeliveryStatusClient
{
    private readonly INotifyRuntime _runtime;
    private readonly FakeNotifyDeliveryStatusClient _fake;
    private readonly IPortalDbContext _dbContext;

    public RoutingNotifyDeliveryStatusClient(
        INotifyRuntime runtime, FakeNotifyDeliveryStatusClient fake, IPortalDbContext dbContext)
    {
        _runtime = runtime;
        _fake = fake;
        _dbContext = dbContext;
    }

    public async Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
        string reference, string? olderThanId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(reference, out var sendId))
        {
            return await _fake.GetEmailStatusesByReferenceAsync(reference, olderThanId, cancellationToken);
        }

        // Vacuously true (AllAsync on an empty sequence) when nothing has sent yet — the fake
        // returns an empty page for that too, so routing there is harmless either way.
        var allMocked = await _dbContext.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.NotifyMessageId != null)
            .AllAsync(r => r.Mocked, cancellationToken);

        if (allMocked)
        {
            return await _fake.GetEmailStatusesByReferenceAsync(reference, olderThanId, cancellationToken);
        }

        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Status, cancellationToken);

        return channel.StatusClient is { } real
            ? await real.GetEmailStatusesByReferenceAsync(reference, olderThanId, cancellationToken)
            : throw new NotifyStatusUnavailableException();
    }

    // An email-log row only holds a message id when Notify really sent it (a mocked send stores
    // none). So when no key is available the simulator has nothing of its own to answer for, and
    // answering would write "delivered" onto a real row for good. Fail closed instead: the
    // reconciler's per-row catch leaves the row pending until a key is readable again.
    public async Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
        string notifyId, CancellationToken cancellationToken = default)
    {
        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Status, cancellationToken);

        return channel.StatusClient is { } real
            ? await real.GetEmailStatusByIdAsync(notifyId, cancellationToken)
            : throw new NotifyStatusUnavailableException();
    }
}
