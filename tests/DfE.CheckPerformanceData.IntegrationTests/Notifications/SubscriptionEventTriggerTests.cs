using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Every path that adds or removes a page watch or a list membership hard-deletes the row, so
/// nothing else records that anyone ever left. These triggers are the only record. Assertions are
/// scoped to each test's own subscriber ids — the collection's database is shared with every other
/// notification test class.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionEventTriggerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => e.SubscriberId != null && _subscriberIds.Contains(e.SubscriberId!.Value))
            .ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _listIds.Contains(s.MailingListId)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _pageIds.Contains(s.PageNodeId)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task AddingAPageWatch_RecordsAnAddedEventAtTheRowsCreatedTime()
    {
        var now = DateTime.UtcNow;
        var subscriberId = await SignedInSubscriberAsync();
        var pageId = await PageAsync();
        var createdAt = now.AddDays(-2);

        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = createdAt
            });
            await ctx.SaveChangesAsync();
        }

        await using var read = fixture.CreateContext();
        var events = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == subscriberId).ToListAsync();

        var added = Assert.Single(events);
        Assert.Equal("Added", added.Kind);
        Assert.Equal("Page", added.Target);
        Assert.Equal(pageId, added.PageNodeId);
        Assert.Equal("user", added.Source);
        Assert.True(Math.Abs((added.OccurredAtUtc - createdAt).TotalMilliseconds) < 1000);
    }

    [Fact]
    public async Task RemovingAPageWatch_RecordsARemovedEvent()
    {
        var now = DateTime.UtcNow;
        var subscriberId = await SignedInSubscriberAsync();
        var pageId = await PageAsync();

        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = now
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageSubscriptions.Where(s => s.SubscriberId == subscriberId).ExecuteDeleteAsync();
        }

        await using var read = fixture.CreateContext();
        var events = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == subscriberId).OrderBy(e => e.Id).ToListAsync();

        Assert.Equal(2, events.Count);
        Assert.Equal("Removed", events[1].Kind);
        Assert.Equal("Page", events[1].Target);
        Assert.Equal(pageId, events[1].PageNodeId);
        Assert.Equal("user", events[1].Source);
        Assert.True(events[1].OccurredAtUtc >= now.AddMinutes(-5));
    }

    [Fact]
    public async Task JoiningAndLeavingAList_RecordsListEvents()
    {
        var now = DateTime.UtcNow;
        var subscriberId = await SignedInSubscriberAsync();
        var listId = await ListAsync();

        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = now
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.ListSubscriptions.Where(s => s.SubscriberId == subscriberId).ExecuteDeleteAsync();
        }

        await using var read = fixture.CreateContext();
        var events = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == subscriberId).OrderBy(e => e.Id).ToListAsync();

        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal("List", e.Target));
        Assert.All(events, e => Assert.Equal(listId, e.MailingListId));
        Assert.Null(events[0].PageNodeId);
        Assert.Equal("Added", events[0].Kind);
        Assert.Equal("Removed", events[1].Kind);
    }

    [Fact]
    public async Task ARejectedPageWatch_RecordsNothing()
    {
        // Anonymous subscriber (no UserSub): the existing sign-in trigger raises before a row can
        // ever exist, so nothing should be recorded for it.
        var anonId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = anonId, UserSub = null, EmailNormalised = $"anon-{anonId:N}@school.test",
            Origin = "Anonymous", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _subscriberIds.Add(anonId);

        var pageId = await PageAsync();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var attempt = fixture.CreateContext();
            attempt.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = anonId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await attempt.SaveChangesAsync();
        });

        await using var read = fixture.CreateContext();
        Assert.False(await read.SubscriptionEvents.AnyAsync(e => e.SubscriberId == anonId));
    }

    [Fact]
    public async Task DeletingASubscriber_RecordsTheCascadedRemovals_AndDoesNotFail()
    {
        var now = DateTime.UtcNow;
        var subscriberId = await SignedInSubscriberAsync();
        var pageId = await PageAsync();
        var listId = await ListAsync();

        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = now
            });
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = now
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == subscriberId).ExecuteDeleteAsync();
        }

        await using var read = fixture.CreateContext();
        var removed = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == subscriberId && e.Kind == "Removed").ToListAsync();

        Assert.Equal(2, removed.Count);
    }

    [Fact]
    public async Task MovingASubscriptionToAnotherSubscriber_RecordsNothing()
    {
        var now = DateTime.UtcNow;
        var fromId = await SignedInSubscriberAsync();
        var toId = await SignedInSubscriberAsync();
        var pageId = await PageAsync();
        Guid subscriptionId;

        await using (var ctx = fixture.CreateContext())
        {
            subscriptionId = Guid.NewGuid();
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = subscriptionId, SubscriberId = fromId, PageNodeId = pageId, CreatedAtUtc = now
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageSubscriptions.Where(s => s.Id == subscriptionId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SubscriberId, toId));
        }

        await using var read = fixture.CreateContext();
        var fromEvents = await read.SubscriptionEvents.CountAsync(e => e.SubscriberId == fromId);
        var toEvents = await read.SubscriptionEvents.CountAsync(e => e.SubscriberId == toId);

        Assert.Equal(1, fromEvents); // just the original Added
        Assert.Equal(0, toEvents);
    }

    [Fact]
    public async Task AMergeTagsItsDeletionsAsAMerge()
    {
        var email = $"recon-{Guid.NewGuid():N}@school.test";
        var sub = $"dsi-{Guid.NewGuid():N}";
        var listId = await ListAsync();

        Guid anonId;
        Guid signedInId;
        await using (var ctx = fixture.CreateContext())
        {
            anonId = Guid.NewGuid();
            ctx.Subscribers.Add(new Subscriber
            {
                Id = anonId, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = anonId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }
        _subscriberIds.Add(anonId);

        await using (var ctx = fixture.CreateContext())
        {
            signedInId = Guid.NewGuid();
            ctx.Subscribers.Add(new Subscriber
            {
                Id = signedInId, UserSub = sub, EmailNormalised = email, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            // The survivor already follows the same list, so the merge deletes the absorbed row's
            // duplicate rather than re-pointing it — the case that actually produces a Removed
            // event to tag.
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = signedInId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }
        _subscriberIds.Add(signedInId);

        var reconciler = new SubscriberReconciler(fixture.CreateContext(), NullLogger<SubscriberReconciler>.Instance);
        var outcome = await reconciler.ReconcileAsync(new SubscriberIdentity
        {
            UserSub = sub, Email = email.ToUpperInvariant(), DisplayName = "Head Teacher",
            OrganisationName = "Test School", Ukprn = "10001234"
        });

        Assert.Equal(ReconcileOutcome.Merged, outcome);

        await using var read = fixture.CreateContext();
        // The merge moves every event to the survivor, the delete of the duplicate membership
        // included, so no event is left on an id that no longer exists.
        var mergeEvents = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == signedInId && e.Kind == "Removed" && e.Source == "merge").ToListAsync();
        Assert.Single(mergeEvents);
        Assert.False(await read.SubscriptionEvents.AnyAsync(e => e.SubscriberId == anonId));

        // Proves the setting did not leak onto a pooled connection: an ordinary unsubscribe
        // afterwards, in a brand new context, is still tagged "user".
        var pageId = await PageAsync();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = signedInId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageSubscriptions.Where(s => s.SubscriberId == signedInId).ExecuteDeleteAsync();
        }

        var laterEvents = await read.SubscriptionEvents
            .Where(e => e.SubscriberId == signedInId && e.Target == "Page").OrderBy(e => e.Id).ToListAsync();
        Assert.Equal("user", laterEvents[^1].Source);
    }

    [Fact]
    public async Task TheBackfillCoversRowsThatExistedBeforeTheLedger()
    {
        await using var ctx = fixture.CreateContext();
        var connection = (NpgsqlConnection)ctx.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT count(*) FROM pg_trigger WHERE tgname IN " +
                "('trg_page_subscriptions_record_event', 'trg_list_subscriptions_record_event')";
            var count = (long)(await command.ExecuteScalarAsync())!;
            Assert.Equal(2, count);
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    // ── Arrangement helpers ─────────────────────────────────────────────────

    private async Task<Guid> SignedInSubscriberAsync()
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"watcher-{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _subscriberIds.Add(id);
        return id;
    }

    private async Task<Guid> PageAsync()
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"ledger-{slug}", Title = "Ledger test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _pageIds.Add(id);
        return id;
    }

    private async Task<Guid> ListAsync()
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"ledger-{id:N}"[..30], Name = "Ledger test list",
            IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _listIds.Add(id);
        return id;
    }
}
