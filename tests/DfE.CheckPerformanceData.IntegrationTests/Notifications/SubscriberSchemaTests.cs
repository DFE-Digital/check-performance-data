using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Pins the rules the subscriber schema enforces at the database rather than in a service, because
/// each of them is a rule a later importer, backfill or admin screen must not be able to route
/// around. Runs against real Postgres: partial unique indexes and plpgsql triggers have no
/// in-memory equivalent, so a provider-agnostic test would prove nothing.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberSchemaTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _pageNodeIds = [];
    private readonly List<Guid> _mailingListIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    // Scoped to this class's own rows. Deleting by table would pass alone and fail in the full gate
    // against rows another class is still using.
    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageNodeIds.Contains(s.PageNodeId!.Value))
            .Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _mailingListIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters()
            .Where(p => _pageNodeIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private Subscriber SignedIn(string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        return new Subscriber
        {
            Id = id,
            UserSub = $"sub-{id}",
            EmailNormalised = email ?? $"{id}@school.test",
            Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    private Subscriber Anonymous(string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        return new Subscriber
        {
            Id = id,
            UserSub = null,
            EmailNormalised = email ?? $"{id}@example.test",
            Origin = "Anonymous",
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    private PageNode Page()
    {
        var id = Guid.NewGuid();
        _pageNodeIds.Add(id);
        var slug = id.ToString("N")[..12];
        return new PageNode
        {
            Id = id,
            Segment = slug,
            Path = $"schema-test-{slug}",
            Title = "Schema test page",
            PageType = "content",
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow
        };
    }

    private MailingList List()
    {
        var id = Guid.NewGuid();
        _mailingListIds.Add(id);
        return new MailingList
        {
            Id = id,
            Key = $"schema-test-{id:N}"[..40],
            Name = "Schema test list",
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    // ── Who can follow a page ────────────────────────────────────────────────
    //
    // A page follow needs a subscriber who is signed in, or who clicked the link in a confirmation
    // email. An address that somebody only typed into a form must never get page-change emails.

    [Fact]
    public async Task PageSubscription_ForAnUnconfirmedAnonymousSubscriber_IsRejectedByTheDatabase()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        var page = Page();
        ctx.Subscribers.Add(subscriber);
        ctx.PageNodes.Add(page);
        await ctx.SaveChangesAsync();

        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = page.Id,
            CreatedAtUtc = DateTime.UtcNow
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Contains("requires a signed-in or confirmed subscriber", ex.InnerException!.Message);
    }

    [Fact]
    public async Task PageSubscription_ForAConfirmedAnonymousSubscriber_IsAccepted_WithTheNamesItWasGiven()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        subscriber.ConfirmedAtUtc = DateTime.UtcNow;
        var page = Page();
        ctx.Subscribers.Add(subscriber);
        ctx.PageNodes.Add(page);
        await ctx.SaveChangesAsync();

        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = page.Id,
            CreatedAtUtc = DateTime.UtcNow,
            FirstName = "Sam",
            LastName = "Jones"
        });
        await ctx.SaveChangesAsync();

        await using var read = fixture.CreateContext();
        var row = await read.PageSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Equal("Sam", row.FirstName);
        Assert.Equal("Jones", row.LastName);
    }

    [Fact]
    public async Task PageSubscription_ForASignedInSubscriber_IsAccepted()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = SignedIn();
        var page = Page();
        ctx.Subscribers.Add(subscriber);
        ctx.PageNodes.Add(page);
        await ctx.SaveChangesAsync();

        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = page.Id,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await ctx.PageSubscriptions.CountAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task ListSubscription_ForAnAnonymousSubscriber_IsAccepted()
    {
        // The deliberate asymmetry: a mailing list is a recruitment surface and is open to an
        // address that has not signed in. Only page watching is restricted.
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        var list = List();
        ctx.Subscribers.Add(subscriber);
        ctx.MailingLists.Add(list);
        await ctx.SaveChangesAsync();

        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            MailingListId = list.Id,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.SubscriberId == subscriber.Id));
    }

    // ── Duplicate rules ──────────────────────────────────────────────────────

    [Fact]
    public async Task FollowingTheSamePageTwice_ViolatesTheUniqueIndex()
    {
        // Idempotency is the endpoint's job, but the guarantee is the database's: a
        // read-then-insert races a double-submitted form and the index is what closes that.
        await using var ctx = fixture.CreateContext();
        var subscriber = SignedIn();
        var page = Page();
        ctx.Subscribers.Add(subscriber);
        ctx.PageNodes.Add(page);
        await ctx.SaveChangesAsync();

        for (var i = 0; i < 2; i++)
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(),
                SubscriberId = subscriber.Id,
                PageNodeId = page.Id,
                CreatedAtUtc = DateTime.UtcNow
            });
        }

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task TwoSubscribers_WithTheSameUserSub_ViolateThePartialUniqueIndex()
    {
        await using var ctx = fixture.CreateContext();
        var first = SignedIn();
        ctx.Subscribers.Add(first);
        await ctx.SaveChangesAsync();

        var duplicate = SignedIn();
        duplicate.UserSub = first.UserSub;
        ctx.Subscribers.Add(duplicate);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task TwoAnonymousSubscribers_WithTheSameAddress_ViolateThePartialUniqueIndex()
    {
        await using var ctx = fixture.CreateContext();
        var address = $"dupe-{Guid.NewGuid():N}@example.test";
        ctx.Subscribers.Add(Anonymous(address));
        await ctx.SaveChangesAsync();

        ctx.Subscribers.Add(Anonymous(address));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task TwoSignedInSubscribers_MayShareAnAddress_BecauseTwoAccountsAreTwoAccounts()
    {
        // Deliberately permitted. DfE Sign-in can issue two accounts on one address, and a global
        // unique index on the address would turn that into a failed sign-in here. Send-time
        // de-duplication by address is the backstop, not a constraint that breaks login.
        await using var ctx = fixture.CreateContext();
        var address = $"shared-{Guid.NewGuid():N}@school.test";
        ctx.Subscribers.Add(SignedIn(address));
        ctx.Subscribers.Add(SignedIn(address));

        await ctx.SaveChangesAsync();

        Assert.Equal(2, await ctx.Subscribers.CountAsync(s => s.EmailNormalised == address));
    }

    [Fact]
    public async Task TwoTokens_WithTheSameHash_ViolateTheUniqueIndex()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = SignedIn();
        ctx.Subscribers.Add(subscriber);
        await ctx.SaveChangesAsync();

        var hash = $"hash-{Guid.NewGuid():N}";
        for (var i = 0; i < 2; i++)
        {
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(),
                SubscriberId = subscriber.Id,
                TokenHash = hash,
                Scope = "UnsubscribeAll",
                CreatedAtUtc = DateTime.UtcNow
            });
        }

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    // ── Deleting a page must not destroy the record of who followed it ───────

    [Fact]
    public async Task SoftDeletingAPage_LeavesItsSubscriptionsIntact()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = SignedIn();
        var page = Page();
        ctx.Subscribers.Add(subscriber);
        ctx.PageNodes.Add(page);
        await ctx.SaveChangesAsync();

        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriber.Id,
            PageNodeId = page.Id,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        // What PageNodeService.DeleteAsync does: a soft delete, so the row stays and the query
        // filter hides it.
        page.DeletedDate = DateTime.UtcNow;
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.PageSubscriptions.CountAsync(s => s.PageNodeId == page.Id));
        Assert.False(await verify.PageNodes.AnyAsync(p => p.Id == page.Id));
        Assert.True(await verify.PageNodes.IgnoreQueryFilters().AnyAsync(p => p.Id == page.Id));
    }

    // ── Delivery reconciliation columns ──────────────────────────────────────

    [Fact]
    public async Task DeliveryReconciliationColumns_RoundTrip()
    {
        await using var ctx = fixture.CreateContext();
        var slug = Guid.NewGuid().ToString("N")[..12];
        var page = new PageNode
        {
            Id = Guid.NewGuid(), Segment = slug, Path = $"delivery-cols-{slug}",
            Title = "Delivery columns page", PageType = "content",
            CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        };
        _pageNodeIds.Add(page.Id);
        ctx.PageNodes.Add(page);

        var subscriber = SignedIn();
        subscriber.SuppressionClearedAtUtc = DateTime.UtcNow.AddDays(-1);
        ctx.Subscribers.Add(subscriber);

        var send = new NotificationSend
        {
            Id = Guid.NewGuid(), Kind = "PageChanged", PageNodeId = page.Id,
            Subject = "Subject", CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1,
            DeliveryNextCheckAtUtc = DateTime.UtcNow.AddMinutes(10),
            DeliveryReconciledAtUtc = DateTime.UtcNow
        };
        ctx.NotificationSends.Add(send);

        var recipient = new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = send.Id, SubscriberId = subscriber.Id,
            Status = "Sent", CreatedAtUtc = DateTime.UtcNow, SentAtUtc = DateTime.UtcNow,
            NotifyMessageId = Guid.NewGuid().ToString(),
            DeliveryStatus = "delivered", DeliveryStatusAtUtc = DateTime.UtcNow
        };
        ctx.NotificationSendRecipients.Add(recipient);

        await ctx.SaveChangesAsync();

        // Compared against a second, independent read rather than the in-memory value written
        // above: Postgres stores timestamptz at microsecond precision, one tick finer than .NET's
        // DateTime, so the value this process holds is never bit-identical to what comes back.
        await using var firstRead = fixture.CreateContext();
        var firstSend = await firstRead.NotificationSends.SingleAsync(s => s.Id == send.Id);
        var firstRecipient = await firstRead.NotificationSendRecipients.SingleAsync(r => r.Id == recipient.Id);
        var firstSubscriber = await firstRead.Subscribers.SingleAsync(s => s.Id == subscriber.Id);

        await using var secondRead = fixture.CreateContext();
        var secondSend = await secondRead.NotificationSends.SingleAsync(s => s.Id == send.Id);
        var secondRecipient = await secondRead.NotificationSendRecipients.SingleAsync(r => r.Id == recipient.Id);
        var secondSubscriber = await secondRead.Subscribers.SingleAsync(s => s.Id == subscriber.Id);

        Assert.NotNull(firstSend.DeliveryNextCheckAtUtc);
        Assert.NotNull(firstSend.DeliveryReconciledAtUtc);
        Assert.NotNull(firstRecipient.DeliveryStatusAtUtc);
        Assert.NotNull(firstSubscriber.SuppressionClearedAtUtc);

        Assert.Equal(firstSend.DeliveryNextCheckAtUtc, secondSend.DeliveryNextCheckAtUtc);
        Assert.Equal(firstSend.DeliveryReconciledAtUtc, secondSend.DeliveryReconciledAtUtc);
        Assert.Equal(firstRecipient.DeliveryStatusAtUtc, secondRecipient.DeliveryStatusAtUtc);
        Assert.Equal(firstSubscriber.SuppressionClearedAtUtc, secondSubscriber.SuppressionClearedAtUtc);
    }

    [Fact]
    public async Task DigestCadence_DefaultsToImmediateAtTheDatabase()
    {
        await using var ctx = fixture.CreateContext();
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);

        // Raw SQL, not the entity: the CLR default would mask a missing database default, and the
        // point of the column default is the row an importer inserts without naming every column.
        await ctx.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO subscribers (id, email_normalised, origin, created_at_utc)
            VALUES ({id}, {$"{id}@school.test"}, 'Anonymous', {DateTime.UtcNow})
            """);

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal("Immediate", subscriber.DigestCadence);
    }

    // ── Names at sign-up ───────────────────────────────────────────────────

    [Fact]
    public async Task MailingList_NameCollection_DefaultsToNone()
    {
        await using var ctx = fixture.CreateContext();
        var list = List();
        ctx.MailingLists.Add(list);
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        Assert.Equal(NameCollection.None, (await verify.MailingLists.SingleAsync(l => l.Id == list.Id)).NameCollection);
    }

    [Fact]
    public async Task ListSubscription_StoresFirstAndLastName()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        var list = List();
        ctx.Subscribers.Add(subscriber);
        ctx.MailingLists.Add(list);
        await ctx.SaveChangesAsync();

        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriber.Id, MailingListId = list.Id,
            CreatedAtUtc = DateTime.UtcNow, FirstName = "Zebedee", LastName = "Quennell"
        });
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        var membership = await verify.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Equal("Zebedee", membership.FirstName);
        Assert.Equal("Quennell", membership.LastName);
    }

    [Fact]
    public async Task ConfirmToken_StoresPendingNames()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        ctx.Subscribers.Add(subscriber);
        await ctx.SaveChangesAsync();

        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = subscriber.Id, TokenHash = $"hash-{subscriber.Id:N}",
            Scope = "ConfirmAddress", CreatedAtUtc = DateTime.UtcNow,
            PendingFirstName = "Ottoline", PendingLastName = "Vasquez-Hart"
        });
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        var token = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id);
        Assert.Equal("Ottoline", token.PendingFirstName);
        Assert.Equal("Vasquez-Hart", token.PendingLastName);
    }

    [Fact]
    public async Task DeletingASubscriber_KeepsTheirRecipientRows_WithNoSubscriber()
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = Anonymous();
        subscriber.ConfirmedAtUtc = DateTime.UtcNow;
        ctx.Subscribers.Add(subscriber);
        var send = new NotificationSend
        {
            Id = Guid.NewGuid(), Kind = "PageChanged", Subject = "Schema test", CreatedAtUtc = DateTime.UtcNow
        };
        ctx.NotificationSends.Add(send);
        await ctx.SaveChangesAsync();

        var recipient = new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = send.Id, SubscriberId = subscriber.Id, Status = "Pending"
        };
        ctx.NotificationSendRecipients.Add(recipient);
        await ctx.SaveChangesAsync();

        ctx.Subscribers.Remove(subscriber);
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        var read = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipient.Id);
        Assert.Null(read.SubscriberId);

        await verify.NotificationSendRecipients.Where(r => r.Id == recipient.Id).ExecuteDeleteAsync();
        await verify.NotificationSends.Where(s => s.Id == send.Id).ExecuteDeleteAsync();
    }
}
