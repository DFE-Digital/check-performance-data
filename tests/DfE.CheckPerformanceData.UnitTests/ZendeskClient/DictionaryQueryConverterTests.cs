using System.Net;
using System.Text;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using Refit;

namespace DfE.CheckPerformanceData.Application.UnitTests.ZendeskClient;

public sealed class DictionaryQueryConverterTests
{
    [Fact]
    public async Task GetTicketsForView_WritesEachEntryAsQueryPair()
    {
        var handler = new CaptureHandler();
        var api = CreateApi(handler);

        await api.GetTicketsForView(77, new Dictionary<string, object>
        {
            ["sort_by"] = "created_at",
            ["per_page"] = 25,
        });

        Assert.Equal("/api/v2/views/77/tickets", handler.Request!.RequestUri!.AbsolutePath);
        Assert.Equal("?sort_by=created_at&per_page=25", handler.Request.RequestUri.Query);
    }

    [Fact]
    public async Task GetTicketsForView_OmitsQuery_WhenDictionaryIsNull()
    {
        var handler = new CaptureHandler();
        var api = CreateApi(handler);

        await api.GetTicketsForView(77);

        Assert.Equal(string.Empty, handler.Request!.RequestUri!.Query);
    }

    [Fact]
    public async Task GetTicketsForView_EscapesValues()
    {
        var handler = new CaptureHandler();
        var api = CreateApi(handler);

        await api.GetTicketsForView(77, new Dictionary<string, object> { ["q"] = "a b&c" });

        Assert.Equal("?q=a%20b%26c", handler.Request!.RequestUri!.Query);
    }

    // ForGenerated uses only the compile-time request builder, so these tests fail if
    // the method falls back to the reflection builder.
    private static IZendeskApi CreateApi(HttpMessageHandler handler) =>
        RestService.ForGenerated<IZendeskApi>(
            new HttpClient(handler) { BaseAddress = new Uri("https://example.zendesk.com") },
            new RefitSettings { ContentSerializer = new NewtonsoftJsonContentSerializer() });

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"tickets\":[]}", Encoding.UTF8, "application/json"),
            });
        }
    }
}
