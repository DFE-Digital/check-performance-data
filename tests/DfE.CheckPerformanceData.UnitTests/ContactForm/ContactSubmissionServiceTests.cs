using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ContactSubmissionServiceTests
{
    private readonly IContactTicketGateway _gateway = Substitute.For<IContactTicketGateway>();
    private readonly IContactAttachmentStore _store = Substitute.For<IContactAttachmentStore>();
    private readonly IQueueService _queue = Substitute.For<IQueueService>();
    private readonly IContactMessageStore _messages = Substitute.For<IContactMessageStore>();
    private static readonly DateTime Now = new(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc);

    private ContactSubmissionService Sut() => new(
        new ContactTicketBuilder(Options.Create(ContactFormTestDefinitions.Settings())),
        _gateway, _store, _messages, _queue, new FakeTimeProvider(new DateTimeOffset(Now)),
        NullLogger<ContactSubmissionService>.Instance);

    private static ContactSubmission Submission() => new()
    {
        RequesterEmail = "name@example.com",
        RequesterName = "Sam Example",
        Subject = "A subject",
        Description = "A description",
        QueryType = "other_enquiry",
        IsSignedIn = false,
        Answers = [new ContactAnswer("uln", 1234567890L), new ContactAnswer("keyStages", new[] { "ks2_cypmd" })],
        Questions = [new ContactAnsweredQuestion("Subject", "A subject")],
    };

    private static bool IsGuid(string value) => Guid.TryParse(value, out _);

    private static readonly ContactAttachment File1 = new("results.xlsx", [1, 2, 3]);

    [Fact]
    public async Task SendAsync_uploads_the_files_and_creates_the_ticket_with_their_tokens()
    {
        _gateway.UploadAsync("results.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns("token-1");
        _gateway.CreateTicketAsync(default!, default!, default).ReturnsForAnyArgs(555L);

        var result = await Sut().SendAsync(Submission(), [File1], CancellationToken.None);

        Assert.Equal(555L, result.TicketId);
        Assert.False(result.Queued);
        await _gateway.Received(1).CreateTicketAsync(
            Arg.Is<CreateTicketRequestDto>(t => t.Ticket.Comment!.Uploads!.SequenceEqual(new[] { "token-1" })),
            Arg.Is<string>(key => IsGuid(key)),
            Arg.Any<CancellationToken>());
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync<ContactTicketMessage>(default!, default!, default);
    }

    [Fact]
    public async Task SendAsync_when_the_Zendesk_call_times_out_queues_the_message()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ThrowsAsyncForAnyArgs(new TaskCanceledException("timeout"));

        var result = await Sut().SendAsync(Submission(), [], CancellationToken.None);

        Assert.True(result.Queued);
        await _queue.ReceivedWithAnyArgs(1).EnqueueAsync<ContactTicketMessage>(default!, default!, default);
    }

    [Fact]
    public async Task SendAsync_when_the_request_is_cancelled_does_not_queue_the_message()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _gateway.CreateTicketAsync(default!, default!, default).ThrowsAsyncForAnyArgs(new TaskCanceledException("cancelled"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut().SendAsync(Submission(), [], cts.Token));

        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync<ContactTicketMessage>(default!, default!, default);
    }

    [Fact]
    public async Task SendAsync_with_no_files_sends_no_uploads()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ReturnsForAnyArgs(555L);

        await Sut().SendAsync(Submission(), [], CancellationToken.None);

        await _gateway.Received(1).CreateTicketAsync(
            Arg.Is<CreateTicketRequestDto>(t => t.Ticket.Comment!.Uploads == null),
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_when_Zendesk_fails_stores_the_files_and_queues_the_message()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ThrowsAsyncForAnyArgs(new ZendeskApiException("down"));
        _store.SaveAsync(Arg.Any<Guid>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns("blob-1");

        var result = await Sut().SendAsync(Submission(), [File1], CancellationToken.None);

        Assert.True(result.Queued);
        await _queue.Received(1).EnqueueAsync(
            QueueOptions.ContactQueue,
            Arg.Is<ContactTicketMessage>(m =>
                m.QueryType == "other_enquiry"
                && m.Ticket.Ticket.Comment!.Uploads == null
                && m.Attachments.Single() == new QueuedContactAttachment("results.xlsx", "blob-1")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_stores_the_message_and_its_files_before_it_sends_them()
    {
        _store.SaveAsync(Arg.Any<Guid>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns("blob-1");
        _gateway.CreateTicketAsync(default!, default!, default).ReturnsForAnyArgs(555L);

        await Sut().SendAsync(Submission(), [File1], CancellationToken.None);

        Received.InOrder(() =>
        {
            _messages.AddAsync(
                Arg.Is<ContactMessageRecord>(m =>
                    m.Status == ContactMessageStatus.Sending
                    && m.SubmittedAtUtc == Now
                    && m.Subject == "A subject"
                    && m.RequesterEmail == "name@example.com"
                    && m.Questions.Single() == new ContactAnsweredQuestion("Subject", "A subject")
                    && m.Attachments.Single().FileName == "results.xlsx"
                    && m.Attachments.Single().BlobName == "blob-1"
                    && m.Attachments.Single().SizeBytes == 3),
                Arg.Any<CancellationToken>());
            _gateway.CreateTicketAsync(Arg.Any<CreateTicketRequestDto>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task SendAsync_marks_the_message_sent_with_its_ticket_id()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ReturnsForAnyArgs(555L);
        Guid stored = default;
        _messages.AddAsync(Arg.Do<ContactMessageRecord>(m => stored = m.Id), Arg.Any<CancellationToken>());

        await Sut().SendAsync(Submission(), [], CancellationToken.None);

        await _messages.Received(1).MarkSentAsync(stored, 555L, Now, Arg.Any<CancellationToken>());
        await _messages.DidNotReceiveWithAnyArgs().SetStatusAsync(default, default, default);
    }

    [Fact]
    public async Task SendAsync_when_Zendesk_fails_marks_the_message_queued()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ThrowsAsyncForAnyArgs(new ZendeskApiException("down"));
        Guid stored = default;
        _messages.AddAsync(Arg.Do<ContactMessageRecord>(m => stored = m.Id), Arg.Any<CancellationToken>());

        await Sut().SendAsync(Submission(), [], CancellationToken.None);

        await _messages.Received(1).SetStatusAsync(stored, ContactMessageStatus.Queued, Arg.Any<CancellationToken>());
        await _messages.DidNotReceiveWithAnyArgs().MarkSentAsync(default, default, default, default);
    }

    [Fact]
    public async Task SendAsync_when_the_message_cannot_be_stored_sends_nothing()
    {
        _messages.AddAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("db down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut().SendAsync(Submission(), [], CancellationToken.None));
        await _gateway.DidNotReceiveWithAnyArgs().CreateTicketAsync(default!, default!, default);
    }

    [Fact]
    public async Task MarkFailedAsync_sets_the_failed_status()
    {
        var id = Guid.NewGuid();

        await Sut().MarkFailedAsync(id, CancellationToken.None);

        await _messages.Received(1).SetStatusAsync(id, ContactMessageStatus.Failed, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_when_Zendesk_and_the_queue_fail_throws()
    {
        _gateway.CreateTicketAsync(default!, default!, default).ThrowsAsyncForAnyArgs(new ZendeskApiException("down"));
        _queue.EnqueueAsync<ContactTicketMessage>(default!, default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("db down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut().SendAsync(Submission(), [], CancellationToken.None));
    }

    [Fact]
    public async Task SendQueuedAsync_uses_the_submission_id_as_the_idempotency_key_and_marks_the_message_sent()
    {
        var submissionId = Guid.NewGuid();
        _store.GetAsync("blob-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });
        _gateway.UploadAsync("results.xlsx", Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns("token-1");
        _gateway.CreateTicketAsync(default!, default!, default).ReturnsForAnyArgs(777L);

        var ticketId = await Sut().SendQueuedAsync(RoundTrip(submissionId), CancellationToken.None);

        Assert.Equal(777L, ticketId);
        await _gateway.Received(1).CreateTicketAsync(
            Arg.Is<CreateTicketRequestDto>(t => t.Ticket.Comment!.Uploads!.Single() == "token-1"),
            submissionId.ToString(), Arg.Any<CancellationToken>());
        await _messages.Received(1).MarkSentAsync(submissionId, 777L, Now, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendQueuedAsync_turns_the_queued_JSON_values_back_into_their_types()
    {
        _store.GetAsync("blob-1", Arg.Any<CancellationToken>()).Returns(new byte[] { 1 });
        _gateway.UploadAsync(default!, default!, default).ReturnsForAnyArgs("token-1");
        CreateTicketRequestDto? sent = null;
        _gateway.CreateTicketAsync(Arg.Do<CreateTicketRequestDto>(t => sent = t), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(777L);

        await Sut().SendQueuedAsync(RoundTrip(Guid.NewGuid()), CancellationToken.None);

        var values = sent!.Ticket.CustomFields.Select(f => f.Value).ToList();
        Assert.Contains(1234567890L, values);
        Assert.Contains("training_provider", values.OfType<string>());
        Assert.Contains(values, v => v is string[] array && array.SequenceEqual(new[] { "ks2_cypmd" }));
        Assert.DoesNotContain(values, v => v is JsonElement);
    }

    [Fact]
    public async Task SendQueuedAsync_throws_when_a_file_is_missing_and_creates_no_ticket()
    {
        _store.GetAsync("blob-1", Arg.Any<CancellationToken>()).Returns((byte[]?)null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Sut().SendQueuedAsync(RoundTrip(Guid.NewGuid()), CancellationToken.None));
        await _gateway.DidNotReceiveWithAnyArgs().CreateTicketAsync(default!, default!, default);
    }

    // The message as the worker reads it: built by the service, serialised by the queue, and
    // read back from JSON.
    private static ContactTicketMessage RoundTrip(Guid submissionId)
    {
        var submission = new ContactSubmission
        {
            RequesterEmail = "name@example.com",
            RequesterName = "Sam Example",
            Subject = "A subject",
            Description = "A description",
            IsSignedIn = false,
            Answers =
            [
                new ContactAnswer("uln", 1234567890L),
                new ContactAnswer("keyStages", new[] { "ks2_cypmd" }),
                new ContactAnswer("typeOfOrganisation", "training_provider"),
            ],
        };
        var message = new ContactTicketMessage
        {
            SubmissionId = submissionId,
            Ticket = new ContactTicketBuilder(Options.Create(ContactFormTestDefinitions.Settings())).Build(submission),
            Attachments = [new QueuedContactAttachment("results.xlsx", "blob-1")],
        };

        return JsonSerializer.Deserialize<ContactTicketMessage>(JsonSerializer.Serialize(message))!;
    }
}
