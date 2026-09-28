using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Routes delivery-status polling through whichever client is currently effective: real whenever
// INotifyRuntime finds a usable key (Preview/Status ignore the sending switch, same as any other
// preview or read), the database-backed fake otherwise. Registered instead of FakeNotifyDeliveryStatusClient
// directly, which stays registered as a concrete type so this can still fall back to it.
//
// Deliberately does not yet distinguish a send's individual rows by whether they were mocked —
// that needs the mocked column on notification_send_recipients, which arrives with the outbox
// hold behaviour.
public sealed class ResolvedNotifyDeliveryStatusClient : INotifyDeliveryStatusClient
{
    private readonly INotifyRuntime _runtime;
    private readonly FakeNotifyDeliveryStatusClient _fake;

    public ResolvedNotifyDeliveryStatusClient(INotifyRuntime runtime, FakeNotifyDeliveryStatusClient fake)
    {
        _runtime = runtime;
        _fake = fake;
    }

    public async Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
        string reference, string? olderThanId, CancellationToken cancellationToken = default)
    {
        var channel = await _runtime.GetChannelAsync(NotifyChannelPurpose.Status, cancellationToken);

        return channel.StatusClient is { } real
            ? await real.GetEmailStatusesByReferenceAsync(reference, olderThanId, cancellationToken)
            : await _fake.GetEmailStatusesByReferenceAsync(reference, olderThanId, cancellationToken);
    }
}
