using DfE.CheckPerformanceData.Infrastructure.Notify;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public class NotifyClientFactoryTests
{
    // The outbox renews a row's ten-minute claim just before it calls GOV.UK Notify. A call that
    // can run for longer than the claim lets another worker take the row and send it again, so
    // every call stops well inside it. The SDK call takes no cancellation token, so the limit is
    // on the HTTP client the SDK uses.
    [Fact]
    public void TheHttpClient_StopsEachCallWellInsideTheOutboxClaim()
    {
        using var http = NotifyClientFactory.CreateHttpClient();

        Assert.Equal(NotifyClientFactory.RequestTimeout, http.Timeout);
        Assert.InRange(NotifyClientFactory.RequestTimeout, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Create_BuildsAClientForTheKey()
    {
        var client = new NotifyClientFactory().Create($"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}");

        Assert.IsType<global::Notify.Client.NotificationClient>(client);
    }
}
