using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

internal sealed class EmailLogTestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// The email log against a real database. Rows are stamped far in the future (or the distant past
/// for the purge test) so they sort to the top of the shared table whatever else other tests leave
/// behind, and each test removes its own rows afterwards.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailLogTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Future = new(2199, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly EmailLogTestClock _clock = new(Future);
    private readonly List<string> _recipients = [];
    private ServiceProvider _provider = null!;

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        // Scoped, as in the hosts: the log must resolve a fresh context per call from its own scope.
        services.AddScoped(_ => fixture.CreateContext());
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        _provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => _recipients.Contains(e.Recipient)).ExecuteDeleteAsync();
        await _provider.DisposeAsync();
    }

    private EmailLog Sut() => new(
        _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailLog>.Instance, _clock);

    private string NewRecipient()
    {
        var email = $"log-{Guid.NewGuid():N}@example.test";
        _recipients.Add(email);
        return email;
    }

    private static EmailLogRecord Entry(
        string recipient, EmailLogOutcome outcome = EmailLogOutcome.Sent, string subject = "Subject") => new(
        EmailLogSource.Module, "Generic", recipient, subject, "template-1",
        new Dictionary<string, object?> { ["subject"] = subject, ["body"] = "Body text", ["count"] = 3 },
        "client-ref", "https://example.test/unsubscribe", outcome,
        outcome == EmailLogOutcome.Sent ? null : "Why not", outcome == EmailLogOutcome.Sent ? "msg-1" : null);

    private async Task<Guid> RecordAtAsync(EmailLogRecord record, DateTimeOffset at)
    {
        _clock.Now = at;
        await Sut().RecordAsync(record);
        await using var ctx = fixture.CreateContext();
        return await ctx.EmailLogEntries
            .Where(e => e.Recipient == record.Recipient.Trim().ToLowerInvariant() && e.Subject == record.Subject)
            .Select(e => e.Id).SingleAsync();
    }

    [Fact]
    public async Task Record_then_list_returns_newest_first_and_pages()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, subject: "first"), Future.AddMinutes(1));
        await RecordAtAsync(Entry(to, subject: "second"), Future.AddMinutes(2));
        await RecordAtAsync(Entry(to, subject: "third"), Future.AddMinutes(3));

        var page1 = await Sut().ListAsync(1, 2, null);
        var page2 = await Sut().ListAsync(2, 2, null);

        Assert.Equal(["third", "second"], page1.Entries.Select(e => e.Subject));
        Assert.Equal("first", page2.Entries[0].Subject);
        Assert.True(page1.Total >= 3);
    }

    [Fact]
    public async Task List_filters_by_outcome()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, EmailLogOutcome.Sent, "sent"), Future.AddMinutes(10));
        await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, "failed"), Future.AddMinutes(11));
        await RecordAtAsync(Entry(to, EmailLogOutcome.NotSent, "not sent"), Future.AddMinutes(12));

        var failed = await Sut().ListAsync(1, 10, EmailLogOutcome.Failed);

        Assert.All(failed.Entries, e => Assert.Equal(EmailLogOutcome.Failed, e.Outcome));
        Assert.Equal("failed", failed.Entries[0].Subject);
        Assert.DoesNotContain(failed.Entries, e => e.Subject is "sent" or "not sent");
    }

    [Fact]
    public async Task Get_returns_everything_recorded_with_the_recipient_normalised()
    {
        var to = NewRecipient();
        var id = await RecordAtAsync(
            Entry("  " + to.ToUpperInvariant() + " ", EmailLogOutcome.Failed, "detail"), Future.AddMinutes(20));

        var entry = await Sut().GetAsync(id);

        Assert.NotNull(entry);
        Assert.Equal(to, entry.Recipient);
        Assert.Equal(Future.AddMinutes(20).UtcDateTime, entry.CreatedAtUtc);
        Assert.Equal(EmailLogSource.Module, entry.Source);
        Assert.Equal("Generic", entry.TemplateKey);
        Assert.Equal("template-1", entry.TemplateId);
        Assert.Equal("client-ref", entry.ClientReference);
        Assert.Equal("https://example.test/unsubscribe", entry.UnsubscribeUrl);
        Assert.Equal(EmailLogOutcome.Failed, entry.Outcome);
        Assert.Equal("Why not", entry.OutcomeDetail);
        Assert.Equal("Body text", entry.Personalisation["body"]);
        Assert.Equal("3", entry.Personalisation["count"]);
        Assert.True(entry.CanBeResent);
        Assert.Null(await Sut().GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Delete_removes_the_row_and_reports_whether_it_existed()
    {
        var id = await RecordAtAsync(Entry(NewRecipient()), Future.AddMinutes(30));

        Assert.True(await Sut().DeleteAsync(id));
        Assert.Null(await Sut().GetAsync(id));
        Assert.False(await Sut().DeleteAsync(id));
    }

    [Fact]
    public async Task Mark_resent_stamps_who_and_when()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);

        Assert.True(await Sut().MarkResentAsync(id, "admin@example.test"));

        var entry = await Sut().GetAsync(id);
        Assert.Equal(Future.AddMinutes(45).UtcDateTime, entry!.ResentAtUtc);
        Assert.Equal("admin@example.test", entry.ResentBy);
        Assert.False(entry.CanBeResent);
        Assert.False(await Sut().MarkResentAsync(Guid.NewGuid(), "admin@example.test"));
    }

    [Fact]
    public async Task Delete_for_recipient_removes_only_that_address_ignoring_case()
    {
        var target = NewRecipient();
        var other = NewRecipient();
        await RecordAtAsync(Entry(target, subject: "a"), Future.AddMinutes(50));
        await RecordAtAsync(Entry(target, subject: "b"), Future.AddMinutes(51));
        var keep = await RecordAtAsync(Entry(other, subject: "c"), Future.AddMinutes(52));

        var deleted = await Sut().DeleteForRecipientAsync(" " + target.ToUpperInvariant());

        Assert.Equal(2, deleted);
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.EmailLogEntries.AnyAsync(e => e.Recipient == target));
        Assert.True(await ctx.EmailLogEntries.AnyAsync(e => e.Id == keep));
    }

    [Fact]
    public async Task Purge_removes_only_rows_older_than_the_cutoff()
    {
        var to = NewRecipient();
        var old = await RecordAtAsync(Entry(to, subject: "old"), new DateTimeOffset(1990, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var recent = await RecordAtAsync(Entry(to, subject: "recent"), new DateTimeOffset(1990, 3, 1, 0, 0, 0, TimeSpan.Zero));

        var purged = await Sut().PurgeOlderThanAsync(new DateTime(1990, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(1, purged);
        Assert.Null(await Sut().GetAsync(old));
        Assert.NotNull(await Sut().GetAsync(recent));
    }

    [Fact]
    public async Task Record_truncates_oversized_values_rather_than_failing()
    {
        var to = NewRecipient();
        var longSubject = new string('s', 900);
        var record = Entry(to, EmailLogOutcome.Failed, longSubject) with
        {
            OutcomeDetail = new string('d', 5000),
            UnsubscribeUrl = "https://example.test/" + new string('u', 3000),
            TemplateKey = new string('k', 200)
        };

        _clock.Now = Future.AddMinutes(60);
        await Sut().RecordAsync(record);

        await using var ctx = fixture.CreateContext();
        var row = await ctx.EmailLogEntries.SingleAsync(e => e.Recipient == to);
        Assert.Equal(500, row.Subject.Length);
        Assert.Equal(1000, row.OutcomeDetail!.Length);
        Assert.Equal(2000, row.UnsubscribeUrl!.Length);
        Assert.Equal(60, row.TemplateKey.Length);
    }

    [Fact]
    public async Task Record_never_throws_when_the_database_cannot_be_reached()
    {
        var services = new ServiceCollection();
        services.AddScoped<IPortalDbContext>(_ => throw new InvalidOperationException("no database"));
        await using var broken = services.BuildServiceProvider();
        var sut = new EmailLog(
            broken.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailLog>.Instance, _clock);

        var ex = await Record.ExceptionAsync(() => sut.RecordAsync(Entry(NewRecipient())));

        Assert.Null(ex);
    }

    [Fact]
    public async Task Record_writes_through_its_own_context_and_leaves_the_callers_changes_unsaved()
    {
        // The caller has a pending, unsaved change on its own context — the outbox drain's shape.
        await using var callerContext = _provider.CreateAsyncScope();
        var callerDb = callerContext.ServiceProvider.GetRequiredService<PortalDbContext>();
        var pending = new MailingList
        {
            Id = Guid.NewGuid(), Key = $"log-{Guid.NewGuid():N}"[..30], Name = "Unsaved", CreatedAtUtc = DateTime.UtcNow
        };
        callerDb.MailingLists.Add(pending);
        var to = NewRecipient();

        _clock.Now = Future.AddMinutes(70);
        await Sut().RecordAsync(Entry(to));

        await using var check = fixture.CreateContext();
        Assert.True(await check.EmailLogEntries.AnyAsync(e => e.Recipient == to));
        Assert.False(await check.MailingLists.AnyAsync(l => l.Id == pending.Id));
        Assert.Equal(EntityState.Added, callerDb.Entry(pending).State);
    }
}
