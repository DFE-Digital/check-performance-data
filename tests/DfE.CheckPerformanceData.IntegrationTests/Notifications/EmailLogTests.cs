using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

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

    private const string AdminUserId = "email-log-admin-sub";

    private readonly EmailLogTestClock _clock = new(Future);
    private readonly List<string> _recipients = [];
    private readonly List<Guid> _subscriberIds = [];
    private ServiceProvider _provider = null!;

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        // Scoped, as in the hosts: the log must resolve a fresh context per call from its own scope.
        services.AddScoped(_ => fixture.CreateContext());
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserId.Returns(AdminUserId);
        services.AddSingleton(currentUser);
        _provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => _recipients.Contains(e.Recipient)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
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


    // A confirmation or welcome is sent after a check that the person exists. An erasure that lands
    // between that check and this write has already deleted the log rows, so this one must not bring
    // the address back.
    private static EmailLogRecord ConfirmationEntry(string recipient, string templateKey = "ListSignupConfirmation") => new(
        EmailLogSource.Module, templateKey, recipient, "Confirm", "template-1",
        new Dictionary<string, object?> { ["body"] = "Body text" },
        "list-signup-confirmation", null, EmailLogOutcome.Sent, null, "msg-1");

    private async Task<int> RowCountAsync(string recipient)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.EmailLogEntries.CountAsync(e => e.Recipient == recipient);
    }

    private async Task AddSubscriberAsync(string email, string origin)
    {
        await using var ctx = fixture.CreateContext();
        var id = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, EmailNormalised = email, Origin = origin, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _subscriberIds.Add(id);
    }

    [Theory]
    [InlineData("ListSignupConfirmation")]
    [InlineData("PageFollowConfirmation")]
    [InlineData("PageFollowWelcome")]
    public async Task Record_for_a_sign_up_email_to_an_address_nobody_holds_leaves_no_row(string templateKey)
    {
        var email = NewRecipient();

        await Sut().RecordAsync(ConfirmationEntry(email, templateKey));

        Assert.Equal(0, await RowCountAsync(email));
    }

    [Fact]
    public async Task Record_for_a_sign_up_email_to_an_address_only_a_blocked_row_holds_leaves_no_row()
    {
        var email = NewRecipient();
        await AddSubscriberAsync(email, "Blocked");

        await Sut().RecordAsync(ConfirmationEntry(email));

        Assert.Equal(0, await RowCountAsync(email));
    }

    [Fact]
    public async Task Record_for_a_sign_up_email_to_a_subscriber_keeps_the_row()
    {
        var email = NewRecipient();
        await AddSubscriberAsync(email, "Anonymous");

        await Sut().RecordAsync(ConfirmationEntry(email));

        Assert.Equal(1, await RowCountAsync(email));
    }

    // A test email goes to an address nobody has to hold, and is logged for the admins.
    [Fact]
    public async Task Record_for_a_test_email_to_an_address_nobody_holds_keeps_the_row()
    {
        var email = NewRecipient();

        await Sut().RecordAsync(Entry(email));

        Assert.Equal(1, await RowCountAsync(email));
    }
    [Fact]
    public async Task Record_then_list_returns_newest_first_and_pages()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, subject: "first"), Future.AddMinutes(1));
        await RecordAtAsync(Entry(to, subject: "second"), Future.AddMinutes(2));
        await RecordAtAsync(Entry(to, subject: "third"), Future.AddMinutes(3));

        var page1 = await Sut().ListAsync(1, 2, null, null);
        var page2 = await Sut().ListAsync(2, 2, null, null);

        Assert.Equal(["third", "second"], page1.Entries.Select(e => e.Subject));
        Assert.Equal("first", page2.Entries[0].Subject);
        Assert.True(page1.Total >= 3);
    }

    // A token in an email link acts for the subscriber without a sign-in. The log is open to every
    // admin with the email log grant, so it keeps the path of each link and masks the token.
    [Fact]
    public async Task Record_masks_the_token_in_every_confirm_preferences_and_unsubscribe_link()
    {
        var to = NewRecipient();
        var confirm = "Cf" + Guid.NewGuid().ToString("N");
        var manage = "Mg" + Guid.NewGuid().ToString("N");
        var unsubscribe = "Un" + Guid.NewGuid().ToString("N");
        var record = Entry(to, subject: $"Confirm https://x.test/notifications/confirm/{confirm}") with
        {
            Personalisation = new Dictionary<string, object?>
            {
                ["body"] = $"[Manage](https://x.test/notifications/preferences/{manage}) " +
                           $"[Stop](https://x.test/notifications/unsubscribe/{unsubscribe})",
                ["confirm url"] = $"https://x.test/notifications/confirm/{confirm}",
                ["count"] = 3
            },
            UnsubscribeUrl = $"https://x.test/notifications/unsubscribe/{unsubscribe}",
            OutcomeDetail = $"Refused /notifications/unsubscribe/{unsubscribe}"
        };

        await Sut().RecordAsync(record);

        await using var ctx = fixture.CreateContext();
        var row = await ctx.EmailLogEntries.SingleAsync(e => e.Recipient == to);
        var stored = string.Join("\n", row.Subject, row.PersonalisationJson, row.UnsubscribeUrl, row.OutcomeDetail);
        foreach (var token in new[] { confirm, manage, unsubscribe })
        {
            Assert.DoesNotContain(token, stored);
        }
        Assert.Equal("https://x.test/notifications/unsubscribe/[redacted]", row.UnsubscribeUrl);
        Assert.Contains("/notifications/confirm/[redacted]", row.Subject);
        Assert.Contains("/notifications/preferences/[redacted]", row.PersonalisationJson);
        Assert.Contains("/notifications/confirm/[redacted]", row.PersonalisationJson);
        Assert.Contains("\"count\": 3", row.PersonalisationJson);
    }

    // Rows written before the log masked links get the same mask from the migration.
    [Fact]
    public async Task The_mask_migration_masks_the_tokens_in_a_stored_row()
    {
        var to = NewRecipient();
        var token = "Tk" + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.EmailLogEntries.Add(new EmailLogEntry
            {
                Id = id, CreatedAtUtc = Future.UtcDateTime, Source = "Module", TemplateKey = "Generic",
                Recipient = to, Subject = $"See /notifications/confirm/{token}", Outcome = "Sent",
                PersonalisationJson = $$"""{"body": "[Stop](https://x.test/notifications/unsubscribe/{{token}})", "confirm url": "/Notifications/Confirm/{{token}}", "count": 3}""",
                UnsubscribeUrl = $"https://x.test/notifications/unsubscribe/{token}",
                OutcomeDetail = $"Refused /notifications/preferences/{token}/pages"
            });
            await seed.SaveChangesAsync();
        }

        // A plain command, as the migrator runs it: ExecuteSqlRaw would read {32,} as a format item.
        await using var ctx = fixture.CreateContext();
        await ctx.Database.OpenConnectionAsync();
        foreach (var operation in new DfE.CheckPerformanceData.Persistence.Migrations.MaskEmailLogTokenLinks().UpOperations
                     .OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>())
        {
            await using var command = ctx.Database.GetDbConnection().CreateCommand();
            command.CommandText = operation.Sql;
            await command.ExecuteNonQueryAsync();
        }

        var row = await ctx.EmailLogEntries.AsNoTracking().SingleAsync(e => e.Id == id);
        Assert.DoesNotContain(token, string.Join("\n", row.Subject, row.PersonalisationJson, row.UnsubscribeUrl, row.OutcomeDetail));
        Assert.Equal("See /notifications/confirm/[redacted]", row.Subject);
        Assert.Equal("https://x.test/notifications/unsubscribe/[redacted]", row.UnsubscribeUrl);
        Assert.Equal("Refused /notifications/preferences/[redacted]/pages", row.OutcomeDetail);
        Assert.Contains("\"confirm url\": \"/Notifications/Confirm/[redacted]\"", row.PersonalisationJson);
        Assert.Contains("\"count\": 3", row.PersonalisationJson);
    }


    // A page number from the address bar can be as large as an int. The offset must not overflow.
    [Theory]
    [InlineData(null)]
    [InlineData("anything")]
    public async Task List_with_a_huge_page_number_returns_an_empty_page(string? search)
    {
        var page = await Sut().ListAsync(int.MaxValue, 50, null, search);

        Assert.Empty(page.Entries);
    }

    [Fact]
    public async Task Get_carries_the_kind_of_the_send_the_client_reference_names()
    {
        var email = NewRecipient();
        var sendId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "DailyDigest", Subject = "Summary", CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        try
        {
            await Sut().RecordAsync(Entry(email) with { ClientReference = sendId.ToString() });
            await using var verify = fixture.CreateContext();
            var id = await verify.EmailLogEntries.Where(e => e.Recipient == email).Select(e => e.Id).SingleAsync();

            Assert.Equal("DailyDigest", (await Sut().GetAsync(id))!.SendKind);
            var listed = await Sut().ListAsync(1, 10, null, email);
            Assert.Equal("DailyDigest", Assert.Single(listed.Entries).SendKind);
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.NotificationSends.Where(s => s.Id == sendId).ExecuteDeleteAsync();
        }
    }
    [Fact]
    public async Task List_filters_by_outcome()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, EmailLogOutcome.Sent, "sent"), Future.AddMinutes(10));
        await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, "failed"), Future.AddMinutes(11));
        await RecordAtAsync(Entry(to, EmailLogOutcome.NotSent, "not sent"), Future.AddMinutes(12));

        var failed = await Sut().ListAsync(1, 10, EmailLogOutcome.Failed, null);

        Assert.All(failed.Entries, e => Assert.Equal(EmailLogOutcome.Failed, e.Outcome));
        Assert.Equal("failed", failed.Entries[0].Subject);
        Assert.DoesNotContain(failed.Entries, e => e.Subject is "sent" or "not sent");
    }

    private static EmailLogRecord WithContent(string recipient, string subject, string body,
        EmailLogOutcome outcome = EmailLogOutcome.Sent) => Entry(recipient, outcome, subject) with
    {
        Personalisation = new Dictionary<string, object?> { ["subject"] = subject, ["body"] = body }
    };

    [Fact]
    public async Task Search_matches_recipient_subject_and_personalisation_content_ignoring_case()
    {
        var token = "zq" + Guid.NewGuid().ToString("N")[..10];
        var byRecipient = $"{token}-who@example.test";
        _recipients.Add(byRecipient);
        await RecordAtAsync(WithContent(byRecipient, "plain a", "plain body"), Future.AddMinutes(100));
        await RecordAtAsync(WithContent(NewRecipient(), "Subject " + token.ToUpperInvariant(), "plain body"), Future.AddMinutes(101));
        await RecordAtAsync(WithContent(NewRecipient(), "plain c", "Only in the body: " + token), Future.AddMinutes(102));
        await RecordAtAsync(WithContent(NewRecipient(), "unrelated", "unrelated"), Future.AddMinutes(103));

        var found = await Sut().ListAsync(1, 20, null, token);

        Assert.Equal(3, found.Total);
        Assert.Equal(["plain c", "Subject " + token.ToUpperInvariant(), "plain a"], found.Entries.Select(e => e.Subject));
        Assert.Equal(3, (await Sut().ListAsync(1, 20, null, "  " + token.ToUpperInvariant() + "  ")).Total);
    }

    [Fact]
    public async Task Search_matches_the_client_reference_so_a_send_can_list_its_emails()
    {
        var reference = Guid.NewGuid().ToString();
        await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.Sent, "first") with { ClientReference = reference }, Future.AddMinutes(110));
        await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.Sent, "second") with { ClientReference = reference }, Future.AddMinutes(111));
        await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.Sent, "other") with { ClientReference = Guid.NewGuid().ToString() }, Future.AddMinutes(112));

        var found = await Sut().ListAsync(1, 20, null, reference);

        Assert.Equal(["second", "first"], found.Entries.Select(e => e.Subject));
    }

    [Fact]
    public async Task Search_treats_percent_underscore_and_backslash_literally()
    {
        var token = "zq" + Guid.NewGuid().ToString("N")[..8];
        await RecordAtAsync(WithContent(NewRecipient(), "literal", $"{token} 50% off a_b c\\d"), Future.AddMinutes(110));
        await RecordAtAsync(WithContent(NewRecipient(), "decoy", $"{token} 50 percent off aXb cd"), Future.AddMinutes(111));

        Assert.Equal(["literal"], (await Sut().ListAsync(1, 20, null, token + " 50% off")).Entries.Select(e => e.Subject));
        Assert.Equal(["literal"], (await Sut().ListAsync(1, 20, null, token + " 50% off a_b")).Entries.Select(e => e.Subject));
        Assert.Equal(["literal"], (await Sut().ListAsync(1, 20, null, "c\\d")).Entries
            .Where(e => e.Subject is "literal" or "decoy").Select(e => e.Subject));
        Assert.Empty((await Sut().ListAsync(1, 20, null, token + " 5%f")).Entries);
        Assert.Empty((await Sut().ListAsync(1, 20, null, token + " 50 percent off a_b")).Entries);
    }

    [Fact]
    public async Task Search_combines_with_the_outcome_filter_and_paging()
    {
        var token = "zq" + Guid.NewGuid().ToString("N")[..10];
        var to = NewRecipient();
        await RecordAtAsync(WithContent(to, "s1", token, EmailLogOutcome.Sent), Future.AddMinutes(120));
        await RecordAtAsync(WithContent(to, "f1", token, EmailLogOutcome.Failed), Future.AddMinutes(121));
        await RecordAtAsync(WithContent(to, "f2", token, EmailLogOutcome.Failed), Future.AddMinutes(122));
        await RecordAtAsync(WithContent(to, "f3", token, EmailLogOutcome.Failed), Future.AddMinutes(123));

        var page1 = await Sut().ListAsync(1, 2, EmailLogOutcome.Failed, token);
        var page2 = await Sut().ListAsync(2, 2, EmailLogOutcome.Failed, token);

        Assert.Equal(3, page1.Total);
        Assert.Equal(["f3", "f2"], page1.Entries.Select(e => e.Subject));
        Assert.Equal(["f1"], page2.Entries.Select(e => e.Subject));
    }

    [Fact]
    public async Task Search_that_matches_nothing_returns_an_empty_page()
    {
        var found = await Sut().ListAsync(1, 20, null, "zq-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(found.Entries);
        Assert.Equal(0, found.Total);
    }

    [Fact]
    public async Task Record_inside_a_resend_scope_stores_the_original_and_outside_it_stores_null()
    {
        var original = await RecordAtAsync(Entry(NewRecipient(), subject: "orig"), Future.AddMinutes(130));
        var to = NewRecipient();

        using (EmailLogResendScope.Begin(original))
        {
            await RecordAtAsync(Entry(to, subject: "again"), Future.AddMinutes(131));
        }
        await RecordAtAsync(Entry(to, subject: "fresh"), Future.AddMinutes(132));

        var list = (await Sut().ListAsync(1, 20, null, to)).Entries.ToDictionary(e => e.Subject);
        Assert.Equal(original, list["again"].ResendOfId);
        Assert.Null(list["fresh"].ResendOfId);
    }

    [Fact]
    public async Task Deleting_the_original_keeps_the_resend_and_clears_its_link()
    {
        var original = await RecordAtAsync(Entry(NewRecipient(), subject: "orig"), Future.AddMinutes(140));
        var to = NewRecipient();
        Guid resend;
        using (EmailLogResendScope.Begin(original))
        {
            resend = await RecordAtAsync(Entry(to, subject: "again"), Future.AddMinutes(141));
        }

        Assert.True(await Sut().DeleteAsync(original));

        var kept = await Sut().GetAsync(resend);
        Assert.NotNull(kept);
        Assert.Null(kept.ResendOfId);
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

    // The bulk delete skips the automatic audit, so the log writes its own entry: who deleted
    // which row, with the address masked and none of the email's content.
    [Fact]
    public async Task Delete_writes_an_audit_entry_with_the_admin_and_a_masked_address()
    {
        var recipient = NewRecipient();
        var id = await RecordAtAsync(Entry(recipient), Future.AddMinutes(41));

        Assert.True(await Sut().DeleteAsync(id));
        Assert.False(await Sut().DeleteAsync(id));

        await using var ctx = fixture.CreateContext();
        var audits = await ctx.AuditEntries.AsNoTracking().Where(a => a.EntityId == id.ToString()).ToListAsync();

        var audit = Assert.Single(audits);
        Assert.Equal("EmailLogEntry", audit.EntityType);
        Assert.Equal("Delete", audit.Action);
        Assert.Equal(AdminUserId, audit.UserId);
        using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!);
        Assert.Equal("Generic", old.RootElement.GetProperty("templateKey").GetString());
        Assert.Equal(RecipientMask.Mask(recipient), old.RootElement.GetProperty("recipient").GetString());
        Assert.DoesNotContain(recipient, audit.OldValues);
        Assert.DoesNotContain("Body text", audit.OldValues);
    }

    [Fact]
    public async Task Mark_resent_stamps_who_and_when()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);

        Assert.NotNull(await Sut().TryClaimResendAsync(id, "admin@example.test"));

        var entry = await Sut().GetAsync(id);
        Assert.Equal(Future.AddMinutes(45).UtcDateTime, entry!.ResentAtUtc);
        Assert.Equal("admin@example.test", entry.ResentBy);
        Assert.True(entry.CanBeResent);
        Assert.Null(await Sut().TryClaimResendAsync(Guid.NewGuid(), "admin@example.test"));
    }

    [Fact]
    public async Task Claim_resend_refuses_a_second_claim_within_the_cooldown()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);

        Assert.NotNull(await Sut().TryClaimResendAsync(id, "first@example.test"));
        _clock.Now = Future.AddMinutes(45).AddSeconds(5);
        Assert.Null(await Sut().TryClaimResendAsync(id, "second@example.test"));

        Assert.Equal("first@example.test", (await Sut().GetAsync(id))!.ResentBy);
    }

    [Fact]
    public async Task Claim_resend_allows_a_new_claim_after_the_cooldown()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);
        Assert.NotNull(await Sut().TryClaimResendAsync(id, "first@example.test"));

        _clock.Now = Future.AddMinutes(45) + IEmailLog.ResendCooldown + TimeSpan.FromSeconds(1);

        Assert.NotNull(await Sut().TryClaimResendAsync(id, "second@example.test"));
    }

    [Fact]
    public async Task Release_resend_claim_puts_back_the_earlier_values_and_ends_the_cooldown()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);
        var claimedAt = (await Sut().TryClaimResendAsync(id, "first@example.test"))!.Value;

        Assert.True(await Sut().ReleaseResendClaimAsync(id, "first@example.test", claimedAt, null, null));

        var entry = await Sut().GetAsync(id);
        Assert.Null(entry!.ResentAtUtc);
        Assert.Null(entry.ResentBy);
        Assert.NotNull(await Sut().TryClaimResendAsync(id, "second@example.test"));
    }

    [Fact]
    public async Task Release_resend_claim_puts_back_an_earlier_resend()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);
        Assert.NotNull(await Sut().TryClaimResendAsync(id, "first@example.test"));
        var earlier = await Sut().GetAsync(id);
        _clock.Now = Future.AddMinutes(45) + IEmailLog.ResendCooldown + TimeSpan.FromSeconds(1);
        var claimedAt = (await Sut().TryClaimResendAsync(id, "second@example.test"))!.Value;

        Assert.True(await Sut().ReleaseResendClaimAsync(
            id, "second@example.test", claimedAt, earlier!.ResentAtUtc, earlier.ResentBy));

        var entry = await Sut().GetAsync(id);
        Assert.NotNull(entry!.ResentAtUtc);
        Assert.Equal(earlier.ResentAtUtc, entry.ResentAtUtc);
        Assert.Equal("first@example.test", entry.ResentBy);
    }

    [Fact]
    public async Task Release_resend_claim_leaves_a_claim_held_by_someone_else()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);
        var claimedAt = (await Sut().TryClaimResendAsync(id, "first@example.test"))!.Value;

        Assert.False(await Sut().ReleaseResendClaimAsync(id, "second@example.test", claimedAt, null, null));

        Assert.Equal("first@example.test", (await Sut().GetAsync(id))!.ResentBy);
    }

    // The same admin can hold a newer claim once the cooldown has passed. A late release from the
    // earlier attempt must not put the old values back over it, or the cooldown opens again.
    [Fact]
    public async Task Release_resend_claim_from_an_earlier_attempt_leaves_a_newer_claim_by_the_same_admin()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45).AddTicks(1234567);
        var firstClaim = (await Sut().TryClaimResendAsync(id, "first@example.test"))!.Value;
        _clock.Now = Future.AddMinutes(45) + IEmailLog.ResendCooldown + TimeSpan.FromSeconds(1);
        var secondClaim = (await Sut().TryClaimResendAsync(id, "first@example.test"))!.Value;

        Assert.False(await Sut().ReleaseResendClaimAsync(id, "first@example.test", firstClaim, null, null));

        Assert.Equal(secondClaim, (await Sut().GetAsync(id))!.ResentAtUtc);
        Assert.True(await Sut().ReleaseResendClaimAsync(id, "first@example.test", secondClaim, null, null));
    }

    [Fact]
    public async Task Claim_resend_lets_one_of_two_simultaneous_claims_win()
    {
        var id = await RecordAtAsync(Entry(NewRecipient(), EmailLogOutcome.NotSent), Future.AddMinutes(40));
        _clock.Now = Future.AddMinutes(45);

        var claims = await Task.WhenAll(
            Sut().TryClaimResendAsync(id, "a@example.test"), Sut().TryClaimResendAsync(id, "b@example.test"));

        Assert.Single(claims, c => c is not null);
    }

    // An attempt that timed out is logged as failed. When Notify turns out to hold the email, the
    // newest failed row for that reference and address says sent, with Notify's id.
    [Fact]
    public async Task MarkFoundSent_sets_the_newest_failed_row_for_the_reference_and_address_to_sent()
    {
        var to = NewRecipient();
        var other = NewRecipient();
        var older = await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, subject: "older"), Future.AddMinutes(1));
        var newer = await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, subject: "newer"), Future.AddMinutes(2));
        var otherRow = await RecordAtAsync(Entry(other, EmailLogOutcome.Failed, subject: "other"), Future.AddMinutes(3));

        var marked = await Sut().MarkFoundSentAsync("client-ref", " " + to.ToUpperInvariant(), "notify-found");

        Assert.True(marked);
        var row = await Sut().GetAsync(newer);
        Assert.Equal(EmailLogOutcome.Sent, row!.Outcome);
        Assert.Equal("notify-found", row.NotifyMessageId);
        Assert.Contains("GOV.UK Notify", row.OutcomeDetail);
        Assert.Equal(EmailLogOutcome.Failed, (await Sut().GetAsync(older))!.Outcome);
        Assert.Equal(EmailLogOutcome.Failed, (await Sut().GetAsync(otherRow))!.Outcome);
    }

    [Fact]
    public async Task MarkFoundSent_changes_nothing_for_another_reference_or_a_row_that_did_not_fail()
    {
        var to = NewRecipient();
        var sent = await RecordAtAsync(Entry(to, EmailLogOutcome.Sent, subject: "sent"), Future.AddMinutes(1));
        var failed = await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, subject: "failed"), Future.AddMinutes(2));

        Assert.False(await Sut().MarkFoundSentAsync("another-ref", to, "notify-found"));

        Assert.Equal(EmailLogOutcome.Failed, (await Sut().GetAsync(failed))!.Outcome);
        Assert.Equal("msg-1", (await Sut().GetAsync(sent))!.NotifyMessageId);
    }

    // A newer row for the same email that is not a failure does not hide the failed row.
    [Fact]
    public async Task MarkFoundSent_skips_a_newer_row_that_did_not_fail_and_marks_the_failed_one()
    {
        var to = NewRecipient();
        var failed = await RecordAtAsync(Entry(to, EmailLogOutcome.Failed, subject: "failed"), Future.AddMinutes(1));
        var sent = await RecordAtAsync(Entry(to, EmailLogOutcome.Sent, subject: "sent"), Future.AddMinutes(2));

        Assert.True(await Sut().MarkFoundSentAsync("client-ref", to, "notify-found"));

        var row = await Sut().GetAsync(failed);
        Assert.Equal(EmailLogOutcome.Sent, row!.Outcome);
        Assert.Equal("notify-found", row.NotifyMessageId);
        Assert.Equal("msg-1", (await Sut().GetAsync(sent))!.NotifyMessageId);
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

    // The purge deletes in batches, each its own statement, so a large backlog never becomes one
    // long delete.
    [Fact]
    public async Task Purge_deletes_in_batches_and_returns_the_total()
    {
        var to = NewRecipient();
        for (var i = 0; i < 5; i++)
            await RecordAtAsync(Entry(to, subject: $"old {i}"), new DateTimeOffset(1990, 1, 1, 0, i, 0, TimeSpan.Zero));
        var recent = await RecordAtAsync(Entry(to, subject: "recent"), new DateTimeOffset(1990, 3, 1, 0, 0, 0, TimeSpan.Zero));

        var deletes = new DeleteCounter();
        var services = new ServiceCollection();
        services.AddScoped(_ => fixture.CreateRetryingContext(deletes));
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        await using var provider = services.BuildServiceProvider();
        var sut = new EmailLog(
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailLog>.Instance, _clock, purgeBatchSize: 2);

        var purged = await sut.PurgeOlderThanAsync(new DateTime(1990, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(5, purged);
        Assert.Equal([2, 2, 1], deletes.Rows);
        Assert.NotNull(await Sut().GetAsync(recent));
    }

    [Fact]
    public async Task Purge_when_cancelled_deletes_nothing()
    {
        var to = NewRecipient();
        var old = await RecordAtAsync(Entry(to, subject: "old"), new DateTimeOffset(1990, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Sut().PurgeOlderThanAsync(new DateTime(1990, 2, 1, 0, 0, 0, DateTimeKind.Utc), new CancellationToken(true)));

        Assert.NotNull(await Sut().GetAsync(old));
    }

    private sealed class DeleteCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public List<int> Rows { get; } = [];

        public override ValueTask<int> NonQueryExecutedAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Replace("\"", "").Contains("DELETE FROM email_log_entries", StringComparison.OrdinalIgnoreCase))
                Rows.Add(result);
            return ValueTask.FromResult(result);
        }
    }

    // A send that finishes as the host shuts down cancels the log write. That is not a failure of
    // the log, so it writes no "could not write" warning to the shared sinks.
    [Fact]
    public async Task Record_when_the_host_is_shutting_down_logs_no_warning()
    {
        var logger = Substitute.For<ILogger<EmailLog>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var sut = new EmailLog(_provider.GetRequiredService<IServiceScopeFactory>(), logger, _clock);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var ex = await Record.ExceptionAsync(() => sut.RecordAsync(Entry(NewRecipient()), cancelled.Token));

        Assert.Null(ex);
        Assert.DoesNotContain(logger.ReceivedCalls(), c =>
            c.GetMethodInfo().Name == nameof(ILogger.Log) && (LogLevel)c.GetArguments()[0]! >= LogLevel.Warning);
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

    [Fact]
    public async Task SentBy_is_stored_from_the_record()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, subject: "by record") with { SentBy = "admin-1" }, Future.AddMinutes(20));

        var row = (await Sut().ListAsync(1, 10, null, to)).Entries.Single();

        Assert.Equal("admin-1", row.SentBy);
        Assert.Equal("admin-1", (await Sut().GetAsync(row.Id))!.SentBy);
    }

    [Fact]
    public async Task SentBy_falls_back_to_the_ambient_scope_and_a_record_value_wins()
    {
        var to = NewRecipient();
        using (EmailLogSentByScope.Begin("scoped-admin"))
        {
            await RecordAtAsync(Entry(to, subject: "by scope"), Future.AddMinutes(21));
            await RecordAtAsync(Entry(to, subject: "by both") with { SentBy = "explicit" }, Future.AddMinutes(22));
        }

        var rows = (await Sut().ListAsync(1, 10, null, to)).Entries;

        Assert.Equal("scoped-admin", rows.Single(r => r.Subject == "by scope").SentBy);
        Assert.Equal("explicit", rows.Single(r => r.Subject == "by both").SentBy);
    }

    [Fact]
    public async Task SentBy_is_null_for_an_automatic_email()
    {
        var to = NewRecipient();
        await RecordAtAsync(Entry(to, subject: "automatic"), Future.AddMinutes(23));

        Assert.Null((await Sut().ListAsync(1, 10, null, to)).Entries.Single().SentBy);
    }
}
