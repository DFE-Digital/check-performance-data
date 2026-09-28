using Notify.Interfaces;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>Builds the SDK's own client from a key. A seam so NotifyClientCache is testable
/// without ever constructing a real <c>Notify.Client.NotificationClient</c>.</summary>
public interface INotifyClientFactory
{
    IAsyncNotificationClient Create(string apiKey);
}

public sealed class NotifyClientFactory : INotifyClientFactory
{
    public IAsyncNotificationClient Create(string apiKey) => new global::Notify.Client.NotificationClient(apiKey);
}
