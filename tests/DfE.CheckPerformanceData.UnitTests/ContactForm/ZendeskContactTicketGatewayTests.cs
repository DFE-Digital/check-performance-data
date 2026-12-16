using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ContactForm;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ZendeskContactTicketGatewayTests
{
    private readonly IZendeskApi _api = Substitute.For<IZendeskApi>();

    private ZendeskContactTicketGateway Sut() => new(
        _api,
        Options.Create(new PollySettings { MaxRetryAttempts = 1, BaseDelayMilliseconds = 1, JitterMilliseconds = 1 }),
        NullLogger<ZendeskContactTicketGateway>.Instance);

    private static CreateTicketRequestDto Ticket()
    {
        var submission = new ContactSubmission
        {
            RequesterEmail = "name@example.com",
            RequesterName = "Sam Example",
            Subject = "A subject",
            Description = "A description",
            IsSignedIn = false,
            Answers = [new ContactAnswer("queryType", "other_enquiry")],
        };
        var ticket = new ContactTicketBuilder(Options.Create(ContactFormTestDefinitions.Settings())).Build(submission);
        ticket.Ticket.Comment!.Uploads = ["token-1"];
        return ticket;
    }

    [Fact]
    public async Task CreateTicketAsync_sends_the_idempotency_key_and_returns_the_ticket_id()
    {
        _api.CreateTicketIdempotent(Arg.Any<CreateTicketRequest>(), Arg.Any<string>())
            .Returns(new CreateTicketResponse { Ticket = new Ticket { Id = 42 } });

        var id = await Sut().CreateTicketAsync(Ticket(), "key-1", CancellationToken.None);

        Assert.Equal(42, id);
        await _api.Received(1).CreateTicketIdempotent(Arg.Any<CreateTicketRequest>(), "key-1");
    }

    [Fact]
    public async Task The_request_body_has_the_requester_form_and_uploads_and_no_empty_type_or_priority()
    {
        CreateTicketRequest? sent = null;
        _api.CreateTicketIdempotent(Arg.Do<CreateTicketRequest>(r => sent = r), Arg.Any<string>())
            .Returns(new CreateTicketResponse { Ticket = new Ticket { Id = 42 } });

        await Sut().CreateTicketAsync(Ticket(), "key-1", CancellationToken.None);

        // The Zendesk client serialises with Newtonsoft, so check the JSON that goes on the wire.
        var ticket = JObject.Parse(JsonConvert.SerializeObject(sent))["ticket"]!;
        Assert.Equal("Sam Example", (string?)ticket["requester"]!["name"]);
        Assert.Equal("name@example.com", (string?)ticket["requester"]!["email"]);
        Assert.Equal(22, (long)ticket["ticket_form_id"]!);
        Assert.Equal(11, (long)ticket["brand_id"]!);
        Assert.Equal("token-1", (string?)ticket["comment"]!["uploads"]![0]);
        Assert.True((bool)ticket["comment"]!["public"]!);
        Assert.Null(ticket["type"]);
        Assert.Null(ticket["priority"]);
        Assert.Null(ticket["status"]);
    }

    [Fact]
    public async Task UploadAsync_returns_the_upload_token()
    {
        _api.UploadFile("results.xlsx", Arg.Any<Stream>())
            .Returns(new UploadResponse { Upload = new Upload { Token = "token-9" } });

        Assert.Equal("token-9", await Sut().UploadAsync("results.xlsx", [1, 2, 3], CancellationToken.None));
    }

    [Fact]
    public async Task UploadAsync_with_no_token_throws()
    {
        _api.UploadFile(Arg.Any<string>(), Arg.Any<Stream>()).Returns(new UploadResponse());

        await Assert.ThrowsAsync<ZendeskApiException>(() => Sut().UploadAsync("a.pdf", [1], CancellationToken.None));
    }
}
