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
    /// <summary>
    /// The longest one call to GOV.UK Notify may take. The SDK calls take no cancellation token,
    /// so the limit is on the HTTP client. It is well inside the outbox's ten-minute claim on a
    /// row: the outbox renews the claim just before the call, so no other worker can take the row
    /// while the call runs. A call that times out is treated as unclear, like a network error.
    /// </summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public static HttpClient CreateHttpClient() => new() { Timeout = RequestTimeout };

    public IAsyncNotificationClient Create(string apiKey) =>
        new global::Notify.Client.NotificationClient(
            new global::Notify.Client.HttpClientWrapper(CreateHttpClient()), apiKey);
}
