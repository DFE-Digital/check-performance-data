using System.Net;
using System.Text;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using Refit;

namespace DfE.CheckPerformanceData.Application.UnitTests.ZendeskClient;

public sealed class ZendeskTicketExternalIdTests
{
    private const string ExternalId = "11111111-2222-3333-4444-555555555555";

    [Fact]
    public async Task Create_sends_the_external_id_in_the_body_and_as_the_idempotency_key()
    {
        var handler = new StubHandler(HttpStatusCode.Created, """{"ticket":{"id":42}}""");

        var response = await Sut(handler).CreateTicketAsync(Ticket(ExternalId));

        Assert.Equal(42, response.Ticket.Id);
        Assert.Equal([ExternalId], handler.Request!.Headers.GetValues("Idempotency-Key"));
        Assert.Equal(ExternalId, (string?)JObject.Parse(handler.Body!)["ticket"]!["external_id"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Create_without_an_external_id_is_refused_before_any_call(string? externalId)
    {
        var handler = new StubHandler(HttpStatusCode.Created, """{"ticket":{"id":42}}""");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Sut(handler).CreateTicketAsync(Ticket(externalId)));

        Assert.Null(handler.Request);
    }

    [Fact]
    public async Task Find_asks_for_the_external_id_and_returns_the_ticket_id()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            $$"""{"tickets":[{"id":42,"external_id":"{{ExternalId}}"}]}""");

        Assert.Equal(42, await Sut(handler).FindTicketIdByExternalIdAsync(ExternalId));

        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal("/api/v2/tickets", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal($"?external_id={ExternalId}", handler.Request.RequestUri.Query);
    }

    [Fact]
    public async Task Find_returns_null_when_there_is_no_ticket()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"tickets":[]}""");

        Assert.Null(await Sut(handler).FindTicketIdByExternalIdAsync(ExternalId));
    }

    [Fact]
    public async Task Find_ignores_a_ticket_with_another_external_id_or_none()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"tickets":[{"id":1,"external_id":"another"},{"id":2,"external_id":null},{"id":3}]}""");

        Assert.Null(await Sut(handler).FindTicketIdByExternalIdAsync(ExternalId));
    }

    [Fact]
    public async Task Find_returns_the_oldest_ticket_when_there_are_two()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            $$"""{"tickets":[{"id":44,"external_id":"{{ExternalId}}"},{"id":43,"external_id":"{{ExternalId}}"}]}""");

        Assert.Equal(43, await Sut(handler).FindTicketIdByExternalIdAsync(ExternalId));
    }

    [Fact]
    public async Task Find_that_is_refused_throws_so_no_ticket_is_made_on_a_guess()
    {
        var handler = new StubHandler(HttpStatusCode.Forbidden, "{}");

        await Assert.ThrowsAsync<ZendeskApiException>(() => Sut(handler).FindTicketIdByExternalIdAsync(ExternalId));
    }

    [Fact]
    public async Task A_create_that_gets_no_answer_in_time_throws_with_the_timeout_as_a_cause()
    {
        var sut = Sut(new SilentHandler(), TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAsync<ZendeskApiException>(() => sut.CreateTicketAsync(Ticket(ExternalId)));

        Assert.Contains(WithCauses(ex), cause => cause is TimeoutException);
    }

    private static IEnumerable<Exception> WithCauses(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
            yield return current;
    }

    private static CreateTicketRequestDto Ticket(string? externalId) => new()
    {
        Ticket = new CreateTicketDto
        {
            Subject = "A subject",
            Comment = CreateTicketCommentDto.InternalNote("A note"),
            ExternalId = externalId,
        },
    };

    private static ZendeskService Sut(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://example.zendesk.com") };
        if (timeout is { } limit)
            client.Timeout = limit;

        return new ZendeskService(
            RestService.ForGenerated<IZendeskApi>(
                client, new RefitSettings { ContentSerializer = new NewtonsoftJsonContentSerializer() }),
            Options.Create(new PollySettings { MaxRetryAttempts = 1, BaseDelayMilliseconds = 1, JitterMilliseconds = 1 }),
            NullLogger<ZendeskService>.Instance);
    }

    private sealed class StubHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The call must be cancelled first.");
        }
    }
}
