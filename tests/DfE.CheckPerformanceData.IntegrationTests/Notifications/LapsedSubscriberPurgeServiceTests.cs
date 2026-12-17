using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting the rows of people who get no email updates any more. The dangerous mistake is deleting
/// somebody who still has something: a membership, a block, an email on its way, or recent
/// activity. So most of these tests prove what is kept. Dates are relative to the real clock,
/// because the ledger triggers stamp events with now().
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class LapsedSubscriberPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Cutoff = DateTime.UtcNow.AddDays(-30);
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-100);

    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _sendIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => (e.SubscriberId != null && _subscriberIds.Contains(e.SubscriberId.Value))
                || (e.MailingListId != null && _listIds.Contains(e.MailingListId.Value)))
            .ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private async Task<int> PurgeAsync(int batchSize = 500)
    {
        await using var ctx = fixture.CreateContext();
        return await new LapsedSubscriberPurgeService(ctx, batchSize).PurgeAsync(Cutoff);
    }

    private async Task<Guid> SeedAsync(
        bool signedIn = false, bool confirmed = true, bool suppressed = false, DateTime? lastSeen = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = $"lapsed-{id:N}@example.test",
            DisplayName = "Ada", OrganisationName = "A school",
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = signedIn || confirmed ? Old : null,
            SuppressedAtUtc = suppressed ? Old : null,
            CreatedAtUtc = Old,
            LastSeenAtUtc = lastSeen
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> ListAsync(bool deleted = false)
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"lapsed-{listId:N}"[..30], Name = "Lapsed test list", CreatedAtUtc = Old,
            DeletedAtUtc = deleted ? Old : null
        });
        await ctx.SaveChangesAsync();
        return listId;
    }

    private async Task JoinAsync(Guid subscriberId, Guid listId)
    {
        await using var ctx = fixture.CreateContext();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = Old
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<Guid> RecipientRowAsync(Guid subscriberId, string status)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var rowId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = NotificationSendKinds.PageChanged, Subject = "Updated", CreatedAtUtc = Old, RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = rowId, NotificationSendId = sendId, SubscriberId = subscriberId, Status = status,
            LastError = status == "Failed" ? "Bad address" : null, SentToEmail = "lapsed@school.test",
            CreatedAtUtc = Old
        });
        await ctx.SaveChangesAsync();
        return rowId;
    }

    private async Task<bool> ExistsAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.Subscribers.AnyAsync(s => s.Id == id);
    }

    [Fact]
    public async Task ALapsedRow_IsDeleted_ItsSendHistoryAndLedgerKeptWithoutTheLink_AndAudited()
    {
        var gone = await SeedAsync();
        var list = await ListAsync();
        await JoinAsync(gone, list);
        await using (var ctx = fixture.CreateContext())
        {
            // Leaving fires the ledger trigger. Backdate the events past the cutoff.
            await ctx.ListSubscriptions.Where(s => s.SubscriberId == gone).ExecuteDeleteAsync();
            await ctx.SubscriptionEvents.Where(e => e.SubscriberId == gone)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.OccurredAtUtc, Old));
        }
        var row = await RecipientRowAsync(gone, "Failed");

        Assert.True(await PurgeAsync() >= 1);

        Assert.False(await ExistsAsync(gone));
        await using var verify = fixture.CreateContext();
        var kept = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == row);
        Assert.Null(kept.SubscriberId);
        Assert.Null(kept.LastError);
        Assert.Null(kept.SentToEmail);
        Assert.Equal(2, await verify.SubscriptionEvents.CountAsync(e => e.MailingListId == list && e.SubscriberId == null));
        Assert.True(await verify.AuditEntries.AnyAsync(a => a.EntityId == "lapsed-subscribers" && a.Action == "PurgeLapsed"));
    }

    [Fact]
    public async Task ASignedInRowNotSeenSinceTheCutoff_IsDeleted()
    {
        var gone = await SeedAsync(signedIn: true, lastSeen: Old);

        await PurgeAsync();

        Assert.False(await ExistsAsync(gone));
    }

    [Fact]
    public async Task RowsThatStillHaveSomething_AreKept()
    {
        var member = await SeedAsync();
        await JoinAsync(member, await ListAsync());
        var memberOfADeletedList = await SeedAsync();
        await JoinAsync(memberOfADeletedList, await ListAsync(deleted: true));
        var blocked = await SeedAsync(suppressed: true);
        var seenRecently = await SeedAsync(signedIn: true, lastSeen: DateTime.UtcNow.AddDays(-1));
        var emailOnItsWay = await SeedAsync();
        await RecipientRowAsync(emailOnItsWay, "Pending");
        var emailBeingSent = await SeedAsync();
        await RecipientRowAsync(emailBeingSent, "Sending");
        // Never confirmed and not signed in: the unconfirmed sign-up purge's row, on its admin's terms.
        var unconfirmed = await SeedAsync(confirmed: false);

        await PurgeAsync();

        foreach (var id in new[] { member, memberOfADeletedList, blocked, seenRecently, emailOnItsWay, emailBeingSent, unconfirmed })
        {
            Assert.True(await ExistsAsync(id), $"{id} should have been kept.");
        }
    }

    [Fact]
    public async Task ARecentLeaveOrToken_KeepsTheRowUntilTheyAreOld()
    {
        var leftRecently = await SeedAsync();
        var list = await ListAsync();
        await JoinAsync(leftRecently, list);
        await using (var ctx = fixture.CreateContext())
        {
            // The leave is stamped now() by the trigger: newer than the cutoff.
            await ctx.ListSubscriptions.Where(s => s.SubscriberId == leftRecently).ExecuteDeleteAsync();
        }
        var askedRecently = await SeedAsync();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(), SubscriberId = askedRecently, TokenHash = Guid.NewGuid().ToString("N"),
                Scope = "ConfirmAddress", CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddDays(7)
            });
            await ctx.SaveChangesAsync();
        }

        await PurgeAsync();

        Assert.True(await ExistsAsync(leftRecently));
        Assert.True(await ExistsAsync(askedRecently));
    }

    [Fact]
    public async Task ManyLapsedRows_AreDeletedInBatches()
    {
        var a = await SeedAsync();
        var b = await SeedAsync();
        var c = await SeedAsync();

        await PurgeAsync(batchSize: 1);

        Assert.False(await ExistsAsync(a));
        Assert.False(await ExistsAsync(b));
        Assert.False(await ExistsAsync(c));
    }
}
