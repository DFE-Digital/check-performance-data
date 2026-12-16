using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ContactMessageAdminServiceTests
{
    private readonly IContactMessageStore _store = Substitute.For<IContactMessageStore>();
    private readonly IContactAttachmentStore _files = Substitute.For<IContactAttachmentStore>();
    private readonly IContactFormDefinitionSource _definitions = Substitute.For<IContactFormDefinitionSource>();
    private readonly IZendeskTicketLinks _links = Substitute.For<IZendeskTicketLinks>();

    private static readonly Guid MessageId = Guid.NewGuid();
    private static readonly Guid AttachmentId = Guid.NewGuid();

    public ContactMessageAdminServiceTests()
    {
        _definitions.Get().Returns(ContactFormTestDefinitions.Simple());
        _links.TicketUrl("555").Returns("https://zendesk.example/agent/tickets/555");
        _store.ListAsync(default, default, default, default, default)
            .ReturnsForAnyArgs(new ContactMessagePage([], 1, 0));
    }

    private ContactMessageAdminService Sut() => new(_store, _files, _definitions, _links);

    private static ContactMessageRecord Message() => new()
    {
        Id = MessageId,
        SubmittedAtUtc = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc),
        QueryType = "other_enquiry",
        RequesterName = "Sam Example",
        RequesterEmail = "name@example.com",
        Subject = "A subject",
        WasSignedIn = true,
        Status = ContactMessageStatus.Sent,
        ZendeskTicketId = 555,
        Questions = [new ContactAnsweredQuestion("Subject", "A subject")],
        Attachments = [new ContactMessageAttachment(AttachmentId, "results.xlsx", 3, "blob/1")],
    };

    [Fact]
    public async Task ListAsync_shows_the_query_type_label_and_the_ticket_link()
    {
        _store.ListAsync(null, null, 1, ContactMessageAdminService.PageSize, Arg.Any<CancellationToken>())
            .Returns(new ContactMessagePage(
                [new ContactMessageRow(MessageId, DateTime.UtcNow, "other_enquiry", "Sam", "name@example.com", "A subject", ContactMessageStatus.Sent, 555)],
                1, 1));

        var list = await Sut().ListAsync(null, null, 1, CancellationToken.None);

        var row = Assert.Single(list.Rows);
        Assert.Equal("Other", row.QueryTypeLabel);
        Assert.Equal("https://zendesk.example/agent/tickets/555", row.ZendeskTicketUrl);
        Assert.Equal(1, list.TotalPages);
    }

    [Fact]
    public async Task ListAsync_offers_only_the_query_types_that_have_a_value()
    {
        var list = await Sut().ListAsync(null, null, 1, CancellationToken.None);

        Assert.Equal(["other_enquiry", "sign_up", "technical"], list.QueryTypes.Select(q => q.Value));
    }

    [Fact]
    public async Task ListAsync_ignores_a_query_type_that_the_form_does_not_offer()
    {
        var list = await Sut().ListAsync("made_up", ContactMessageStatus.Queued, 1, CancellationToken.None);

        Assert.Null(list.SelectedQueryType);
        await _store.Received(1).ListAsync(null, ContactMessageStatus.Queued, 1, ContactMessageAdminService.PageSize, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ListAsync_counts_the_pages()
    {
        _store.ListAsync(default, default, default, default, default)
            .ReturnsForAnyArgs(new ContactMessagePage([], 2, 41));

        var list = await Sut().ListAsync(null, null, 2, CancellationToken.None);

        Assert.Equal(3, list.TotalPages);
        Assert.Equal(2, list.Page);
    }

    [Fact]
    public async Task GetAsync_returns_null_for_an_unknown_message()
    {
        Assert.Null(await Sut().GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task GetAsync_adds_the_query_type_label_and_the_ticket_link()
    {
        _store.GetAsync(MessageId, Arg.Any<CancellationToken>()).Returns(Message());

        var details = await Sut().GetAsync(MessageId, CancellationToken.None);

        Assert.Equal("Other", details!.QueryTypeLabel);
        Assert.Equal("https://zendesk.example/agent/tickets/555", details.ZendeskTicketUrl);
    }

    [Fact]
    public async Task GetJsonAsync_holds_the_answers_and_the_file_names_but_no_blob_names()
    {
        _store.GetAsync(MessageId, Arg.Any<CancellationToken>()).Returns(Message());

        var json = await Sut().GetJsonAsync(MessageId, CancellationToken.None);

        using var document = JsonDocument.Parse(json!);
        var root = document.RootElement;
        Assert.Equal("Sent", root.GetProperty("Status").GetString());
        Assert.Equal("A subject", root.GetProperty("Questions")[0].GetProperty("Answer").GetString());
        Assert.Equal("results.xlsx", root.GetProperty("Attachments")[0].GetProperty("FileName").GetString());
        Assert.DoesNotContain("blob/1", json);
    }

    [Fact]
    public async Task GetAttachmentAsync_returns_the_file_with_its_name()
    {
        _store.GetAsync(MessageId, Arg.Any<CancellationToken>()).Returns(Message());
        _files.GetAsync("blob/1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });

        var file = await Sut().GetAttachmentAsync(MessageId, AttachmentId, CancellationToken.None);

        Assert.Equal("results.xlsx", file!.FileName);
        Assert.Equal([1, 2, 3], file.Content);
    }

    [Fact]
    public async Task GetAttachmentAsync_returns_null_for_a_file_of_another_message()
    {
        _store.GetAsync(MessageId, Arg.Any<CancellationToken>()).Returns(Message());

        Assert.Null(await Sut().GetAttachmentAsync(MessageId, Guid.NewGuid(), CancellationToken.None));
        await _files.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }
}
