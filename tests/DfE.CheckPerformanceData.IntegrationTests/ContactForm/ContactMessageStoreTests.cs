using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.ContactForm;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.ContactForm;

// Each test uses its own query type value, so the tests do not see each other's rows.
[Collection(nameof(PostgresCollection))]
public sealed class ContactMessageStoreTests(PostgresFixture fixture)
{
    private ContactMessageStore Sut() => new(fixture.CreateContext());

    private static ContactMessageRecord Message(string queryType, DateTime submittedAtUtc, ContactMessageStatus status = ContactMessageStatus.Sending) => new()
    {
        Id = Guid.NewGuid(),
        SubmittedAtUtc = submittedAtUtc,
        QueryType = queryType,
        RequesterName = "Sam Example",
        RequesterEmail = "name@example.com",
        Subject = "A subject",
        WasSignedIn = true,
        Status = status,
        Questions = [new ContactAnsweredQuestion("Description", "Line one\nLine two")],
        Attachments = [new ContactMessageAttachment(Guid.NewGuid(), "results.xlsx", 3, "id/blob")],
    };

    [Fact]
    public async Task A_stored_message_reads_back_with_its_answers_and_files()
    {
        var message = Message("store-roundtrip", DateTime.UtcNow);
        await Sut().AddAsync(message, CancellationToken.None);

        var read = await Sut().GetAsync(message.Id, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Equal(ContactMessageStatus.Sending, read.Status);
        Assert.Equal(message.Questions, read.Questions);
        Assert.Equal(message.Attachments, read.Attachments);
        Assert.True(read.WasSignedIn);
    }

    [Fact]
    public async Task MarkSentAsync_records_the_ticket_and_a_later_status_does_not_undo_it()
    {
        var message = Message("store-sent", DateTime.UtcNow);
        await Sut().AddAsync(message, CancellationToken.None);
        var sentAt = new DateTime(2026, 12, 16, 11, 0, 0, DateTimeKind.Utc);

        await Sut().MarkSentAsync(message.Id, 555, sentAt, CancellationToken.None);
        await Sut().SetStatusAsync(message.Id, ContactMessageStatus.Queued, CancellationToken.None);

        var read = await Sut().GetAsync(message.Id, CancellationToken.None);
        Assert.Equal(ContactMessageStatus.Sent, read!.Status);
        Assert.Equal(555, read.ZendeskTicketId);
        Assert.Equal(sentAt, read.SentAtUtc);
    }

    [Fact]
    public async Task ListAsync_pages_newest_first_and_filters_by_status()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 5; i++)
            await Sut().AddAsync(Message("store-list", start.AddMinutes(i), i == 0 ? ContactMessageStatus.Failed : ContactMessageStatus.Sending), CancellationToken.None);

        var page2 = await Sut().ListAsync("store-list", null, 2, 2, CancellationToken.None);
        var failed = await Sut().ListAsync("store-list", ContactMessageStatus.Failed, 1, 20, CancellationToken.None);

        Assert.Equal(5, page2.TotalCount);
        Assert.Equal([start.AddMinutes(2), start.AddMinutes(1)], page2.Rows.Select(r => r.SubmittedAtUtc));
        Assert.Equal(start, Assert.Single(failed.Rows).SubmittedAtUtc);
    }

    [Fact]
    public async Task ListAsync_clamps_a_page_past_the_end_to_the_last_page()
    {
        await Sut().AddAsync(Message("store-clamp", DateTime.UtcNow), CancellationToken.None);

        var page = await Sut().ListAsync("store-clamp", null, 99, 20, CancellationToken.None);

        Assert.Equal(1, page.Page);
        Assert.Single(page.Rows);
    }

    [Fact]
    public async Task A_stored_message_is_not_copied_to_the_audit_table()
    {
        var message = Message("store-audit", DateTime.UtcNow);
        await Sut().AddAsync(message, CancellationToken.None);

        await using var context = fixture.CreateContext();
        var audited = await context.AuditEntries.AnyAsync(a => a.EntityType == "ContactMessage" && a.EntityId == message.Id.ToString());
        Assert.False(audited);
    }
}
