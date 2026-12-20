using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The write side against real Postgres. Idempotency is the theme: every one of these operations is
/// reachable from a double-submitted form or a control whose label has not refreshed, so "do it
/// twice" has to mean the same as "do it once".
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _userSub = $"dsi-{Guid.NewGuid():N}";
    private readonly string _otherSub = $"dsi-other-{Guid.NewGuid():N}";
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var subs = new[] { _userSub, _otherSub };
        var ids = await ctx.Subscribers.Where(s => subs.Contains(s.UserSub!))
            .Select(s => s.Id).ToListAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private SubscriberIdentity Identity(string? sub = null) => new()
    {
        UserSub = sub ?? _userSub,
        Email = "Head.Teacher@School.TEST",
        DisplayName = "Head Teacher",
        OrganisationName = "Test School",
        Ukprn = "10001234"
    };

    private async Task<Guid> SeedPageAsync(string title = "Followed page")
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"svc-test-{slug}", Title = title,
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<string> SeedListAsync(
        bool active = true, string name = "KS4 updates",
        DfE.CheckPerformanceData.Application.Notifications.NameCollection nameCollection =
            DfE.CheckPerformanceData.Application.Notifications.NameCollection.None)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        var key = $"svc-test-{id:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = key, Name = name, IsActive = active, CreatedAtUtc = DateTime.UtcNow,
            NameCollection = nameCollection
        });
        await ctx.SaveChangesAsync();
        return key;
    }

    private SubscriptionService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx, new FakeSourceCheck(), NoRules.Service());

    // A join that read the list just before an admin deleted or closed it must not commit a
    // membership after that change: the query filter would hide it on a deleted list, and a
    // closed list takes no new members. The join takes a share lock on the list row and checks it
    // again, so it waits for the change and then sees it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Join_RacingAListDeleteOrClose_DoesNotJoin(bool delete)
    {
        var key = await SeedListAsync();
        Guid listId;
        await using (var seed = fixture.CreateContext())
        {
            listId = (await seed.MailingLists.SingleAsync(l => l.Key == key)).Id;
            await Sut(seed).FollowPageAsync(Identity(), await SeedPageAsync());
        }

        await using var change = delete
            ? await UncommittedChange.DeleteAsync(fixture.ConnectionString, listId)
            : await UncommittedChange.CloseAsync(fixture.ConnectionString, listId);
        await using var ctx = fixture.CreateContext();

        var result = await change.CommitWhileRunningAsync(() => Sut(ctx).JoinListAsync(Identity(), key));

        Assert.Equal(JoinListResult.NotJoined, result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == listId));
    }

    // An admin saves "collect no names" while a join waits on the list lock. The names the person
    // typed are checked against the setting under the lock, so none are stored.
    [Fact]
    public async Task Join_WhenTheNameSettingChangesWhileItWaits_StoresNoNames()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Optional);
        Guid listId;
        await using (var seed = fixture.CreateContext())
        {
            listId = (await seed.MailingLists.SingleAsync(l => l.Key == key)).Id;
        }

        await using var change = await UncommittedChange.SetNameCollectionAsync(fixture.ConnectionString, listId, "None");
        await using var ctx = fixture.CreateContext();

        var result = await change.CommitWhileRunningAsync(
            () => Sut(ctx).JoinListAsync(Identity(), key, new SubscriberNames("Ada", "Lovelace")));

        Assert.Equal(JoinListResult.Done, result);
        await using var verify = fixture.CreateContext();
        var row = await verify.ListSubscriptions.SingleAsync(s => s.MailingListId == listId);
        Assert.Null(row.FirstName);
        Assert.Null(row.LastName);
    }

    [Fact]
    public async Task AFollowFromAnOlderSession_DoesNotOverwriteTheOrganisationASignInStored()
    {
        var pageId = await SeedPageAsync();
        await using (var first = fixture.CreateContext())
        {
            await Sut(first).FollowPageAsync(Identity(), pageId);
        }

        // The person signs in again under a new organisation: the reconciler stores it.
        await using (var signIn = fixture.CreateContext())
        {
            await signIn.Subscribers.Where(s => s.UserSub == _userSub).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.OrganisationName, "New Trust")
                .SetProperty(s => s.Ukprn, "10009999"));
        }

        // The old browser session still carries the first organisation's claims.
        await using (var older = fixture.CreateContext())
        {
            await Sut(older).FollowPageAsync(Identity(), await SeedPageAsync("Another page"));
        }

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("New Trust", row.OrganisationName);
        Assert.Equal("10009999", row.Ukprn);
    }

    // ── Page watching ───────────────────────────────────────────────────────

    [Fact]
    public async Task FollowPage_WhenAnotherRequestCreatesTheSameSignedInRowFirst_UsesThatRow()
    {
        var pageId = await SeedPageAsync();
        var race = new RacingSubscriberInsert(fixture.ConnectionString);
        await using var ctx = fixture.CreateRetryingContext(race);

        var created = await Sut(ctx).FollowPageAsync(Identity(), pageId);

        Assert.True(created);
        await using var verify = fixture.CreateContext();
        var only = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal(race.RacedId, only.Id);
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == only.Id && s.PageNodeId == pageId));
    }

    // A double click that loses the race is told "already following". The rejected insert, and
    // the audit row staged for it, must not stay tracked: the next save on the same request would
    // try them again and fail, or record a follow that was never written.
    [Fact]
    public async Task FollowPage_WhenAnotherRequestFollowsFirst_LeavesNothingTrackedForTheNextSave()
    {
        var pageId = await SeedPageAsync();
        // The subscriber exists already, so the only insert that races is the follow itself.
        await using (var seed = fixture.CreateContext())
        {
            await Sut(seed).FollowPageAsync(Identity(), await SeedPageAsync("Other page"));
        }
        var race = new RacingWrite<PageSubscription>(fixture.ConnectionString, follow => (
            "INSERT INTO page_subscriptions (id, subscriber_id, page_node_id, created_at_utc) VALUES (@p0, @p1, @p2, now())",
            [Guid.NewGuid(), follow.SubscriberId, follow.PageNodeId]));
        await using var ctx = fixture.CreateRetryingContext(race);

        var created = await Sut(ctx).FollowPageAsync(Identity(), pageId);

        Assert.False(created);
        Assert.DoesNotContain(ctx.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
        await ctx.SaveChangesAsync();
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId));
    }

    // A sign-in with no email claim has nothing to send to. Following or joining with it would
    // create a subscriber row that no email can reach, so nothing is created.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FollowAndJoin_WithABlankAddress_CreateNothing(string blank)
    {
        var pageId = await SeedPageAsync();
        var listKey = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var identity = Identity() with { Email = blank };

        Assert.False(await Sut(ctx).FollowPageAsync(identity, pageId));
        await Sut(ctx).JoinListAsync(identity, listKey);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.UserSub == _userSub));
    }

    // The controller asks the source check first. The service asks it too, so no caller can follow a
    // page or join a list that no published page offers.
    [Fact]
    public async Task FollowPage_WhenNoPublishedPageOffersIt_IsRefused_AndWritesNothing()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        var followed = await new SubscriptionService(ctx, new FakeSourceCheck { Open = false }, NoRules.Service())
            .FollowPageAsync(Identity(), pageId);

        Assert.False(followed);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.UserSub == _userSub));
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId));
    }

    [Fact]
    public async Task JoinList_WhenNoPublishedPageOffersIt_IsRefused_AndWritesNothing()
    {
        var listKey = await SeedListAsync();
        await using var ctx = fixture.CreateContext();

        var joined = await new SubscriptionService(ctx, new FakeSourceCheck { Open = false }, NoRules.Service())
            .JoinListAsync(Identity(), listKey, sourcePageNodeId: Guid.NewGuid());

        Assert.Equal(JoinListResult.NotJoined, joined);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.UserSub == _userSub));
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.Subscriber.UserSub == _userSub));
    }

    [Fact]
    public async Task FollowPageAndJoinList_WhenThePageOffersThem_Succeed()
    {
        var pageId = await SeedPageAsync();
        var listKey = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var sut = new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service());

        Assert.True(await sut.FollowPageAsync(Identity(), pageId));
        Assert.Equal(JoinListResult.Done, await sut.JoinListAsync(Identity(), listKey, sourcePageNodeId: pageId));
    }

    private async Task<Guid> SeedSubscriberAsync(string userSub, string cadence = "Immediate")
    {
        await using var ctx = fixture.CreateContext();
        var id = Guid.NewGuid();
        ctx.Subscribers.Add(new DfE.CheckPerformanceData.Persistence.Entities.Subscriber
        {
            Id = id, UserSub = userSub, EmailNormalised = $"{id:N}@example.test", Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow, DigestCadence = cadence
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<string> CadenceOfAsync(Guid id)
    {
        await using var verify = fixture.CreateContext();
        return await verify.Subscribers.Where(s => s.Id == id).Select(s => s.DigestCadence).SingleAsync();
    }

    [Theory]
    [InlineData("Daily")]
    [InlineData("Weekly")]
    [InlineData("Immediate")]
    public async Task SetCadence_UpdatesEveryRowOfTheUser(string cadence)
    {
        var mine = await SeedSubscriberAsync(_userSub, cadence == "Immediate" ? "Weekly" : "Immediate");
        var theirs = await SeedSubscriberAsync(_otherSub);
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).SetCadenceAsync(_userSub, cadence));

        Assert.Equal(cadence, await CadenceOfAsync(mine));
        Assert.Equal("Immediate", await CadenceOfAsync(theirs));
    }

    [Theory]
    [InlineData("Hourly")]
    [InlineData("daily")]
    [InlineData("")]
    [InlineData(null)]
    public async Task SetCadence_UnknownValue_ChangesNothing(string? cadence)
    {
        var mine = await SeedSubscriberAsync(_userSub, "Weekly");
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync(_userSub, cadence!));

        Assert.Equal("Weekly", await CadenceOfAsync(mine));
    }

    [Fact]
    public async Task SetCadence_NoSubscriberRow_CreatesNothing()
    {
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync(_userSub, "Daily"));
        Assert.False(await Sut(ctx).SetCadenceAsync("  ", "Daily"));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task GetPreferences_ReturnsTheCadence()
    {
        await SeedSubscriberAsync(_userSub, "Daily");
        await using var ctx = fixture.CreateContext();

        var preferences = await Sut(ctx).GetPreferencesAsync(_userSub);

        Assert.Equal("Daily", preferences.Cadence);
    }

    [Fact]
    public async Task FollowPage_CreatesTheSubscriberOnFirstUse_AndNormalisesTheAddress()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).FollowPageAsync(Identity(), pageId);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("head.teacher@school.test", subscriber.EmailNormalised);
        Assert.Equal("SignedIn", subscriber.Origin);
        // No confirmation round trip: the identity provider asserted the address at sign-in, which
        // is stronger proof than a click on a link we emailed.
        Assert.NotNull(subscriber.ConfirmedAtUtc);
        Assert.Equal("Test School", subscriber.OrganisationName);
    }

    [Fact]
    public async Task FollowPage_ALaterRequestWithNoDisplayName_KeepsTheStoredName()
    {
        // The same snapshot rule as sign-in: a missing name claim is not a request to wipe the name.
        var first = await SeedPageAsync();
        var second = await SeedPageAsync("Second page");
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).FollowPageAsync(Identity(), first);
        }

        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).FollowPageAsync(Identity() with { DisplayName = null }, second);
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("Head Teacher", subscriber.DisplayName);
    }

    [Fact]
    public async Task FollowPage_OnFirstUse_TrimsTheOrganisationSnapshot_AndStoresBlankAsNull()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).FollowPageAsync(
            Identity() with { OrganisationName = "  Test School  ", Ukprn = "", OrganisationLaestab = "933/4070" }, pageId);

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("Test School", subscriber.OrganisationName);
        Assert.Null(subscriber.Ukprn);
        Assert.Equal("9334070", subscriber.OrganisationLaestab);
    }

    [Fact]
    public async Task FollowPage_Twice_IsIdempotent()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.FollowPageAsync(Identity(), pageId);
        await sut.FollowPageAsync(Identity(), pageId);

        Assert.Equal(1, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId));
        Assert.Equal(1, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task FollowPage_ForAnExistingSubscriber_DoesNotOverwriteTheStoredAddress()
    {
        // Address reconciliation belongs to the sign-in path (SubscriberReconciler), which runs
        // before any page-follow request reaches this service and already applies the
        // clear-on-move rule. A page-follow finding the row already there must not silently move
        // the address a second time from whatever claims happen to be on this request's session.
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);

        var otherPage = await SeedPageAsync("Second page");
        await sut.FollowPageAsync(Identity() with { Email = "different-address@school.test" }, otherPage);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("head.teacher@school.test", subscriber.EmailNormalised);
    }

    [Fact]
    public async Task UnfollowPage_RemovesOnlyThatPage()
    {
        var kept = await SeedPageAsync("Kept");
        var dropped = await SeedPageAsync("Dropped");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), kept);
        await sut.FollowPageAsync(Identity(), dropped);

        await sut.UnfollowPageAsync(_userSub, dropped);

        Assert.Equal(0, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == dropped));
        Assert.Equal(1, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == kept));
    }

    [Fact]
    public async Task UnfollowPage_WhenNotFollowing_DoesNothingRatherThanThrowing()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).UnfollowPageAsync(_userSub, pageId);

        Assert.Equal(0, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId));
    }

    [Fact]
    public async Task UnfollowPage_CannotTouchAnotherPersonsSubscription()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(_otherSub), pageId);

        await sut.UnfollowPageAsync(_userSub, pageId);

        Assert.Equal(1, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId));
    }

    [Fact]
    public async Task UnfollowPage_RecordsOneRemovedEventOnTheLedger()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);
        var subscriberId = await ctx.Subscribers.Where(s => s.UserSub == _userSub)
            .Select(s => s.Id).SingleAsync();

        await sut.UnfollowPageAsync(_userSub, pageId);

        var events = await ctx.SubscriptionEvents
            .Where(e => e.SubscriberId == subscriberId).OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal("Removed", events[^1].Kind);
    }

    // ── Mailing lists ───────────────────────────────────────────────────────

    [Fact]
    public async Task JoinList_WithASourcePage_StoresIt()
    {
        var key = await SeedListAsync();
        var page = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(Identity(), key, sourcePageNodeId: page);

        await using var verify = fixture.CreateContext();
        var row = await verify.ListSubscriptions.SingleAsync(s => s.Subscriber.UserSub == _userSub);
        Assert.Equal(page, row.SourcePageNodeId);
    }

    [Fact]
    public async Task JoinList_AlreadyMember_KeepsTheFirstSourcePage()
    {
        var key = await SeedListAsync();
        var first = await SeedPageAsync();
        var second = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.JoinListAsync(Identity(), key, sourcePageNodeId: first);
        await sut.JoinListAsync(Identity(), key, sourcePageNodeId: second);

        await using var verify = fixture.CreateContext();
        var row = await verify.ListSubscriptions.SingleAsync(s => s.Subscriber.UserSub == _userSub);
        Assert.Equal(first, row.SourcePageNodeId);
    }

    [Fact]
    public async Task JoinList_WithNoSourcePage_StoresNull()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(Identity(), key);

        await using var verify = fixture.CreateContext();
        var row = await verify.ListSubscriptions.SingleAsync(s => s.Subscriber.UserSub == _userSub);
        Assert.Null(row.SourcePageNodeId);
    }

    [Fact]
    public async Task JoinList_Twice_IsIdempotent()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.JoinListAsync(Identity(), key);
        await sut.JoinListAsync(Identity(), key);

        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_IsCaseInsensitiveOnTheKey()
    {
        // An editor typing "KS4-Updates" into a widget prop must reach the same list as one typing
        // the stored lower-case form.
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(Identity(), key.ToUpperInvariant());

        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_WhenTheListIsClosed_DoesNothing()
    {
        var key = await SeedListAsync(active: false);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key);

        Assert.Equal(JoinListResult.NotJoined, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_WithAnUnknownKey_DoesNotCreateASubscriber()
    {
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), "no-such-list");

        Assert.Equal(JoinListResult.NotJoined, result);
        Assert.Equal(0, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task JoinList_WithAnIdentityThatHasNoAddress_ReportsNotJoined()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity() with { Email = "" }, key);

        Assert.Equal(JoinListResult.NotJoined, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_RequiredNames_WithBlankClaims_JoinsNobody()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key);

        Assert.Equal(JoinListResult.NamesNeeded, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_RequiredNames_WithBlankTypedNames_JoinsNobody()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key, new SubscriberNames(null, null));

        Assert.Equal(JoinListResult.NamesNeeded, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_OptionalNames_WithBlankClaims_Joins()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Optional);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key);

        Assert.Equal(JoinListResult.Done, result);
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_RequiredNames_WithTypedNames_Joins()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key, new SubscriberNames("Zebedee", "Quennell"));

        Assert.Equal(JoinListResult.Done, result);
        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingList.Key == key);
        Assert.Equal("Zebedee", membership.FirstName);
    }

    [Fact]
    public async Task JoinList_RequiredNames_ForAnExistingMember_StaysDone()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.JoinListAsync(Identity(), key, new SubscriberNames("Zebedee", "Quennell"));

        var result = await sut.JoinListAsync(Identity(), key);

        Assert.Equal(JoinListResult.Done, result);
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task JoinList_RequiredNames_WithBlankNames_DoesNotCreateASubscriber()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(Identity(), key);

        Assert.Equal(0, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task FollowPage_ForAnUnknownPage_StoresNothing()
    {
        await using var ctx = fixture.CreateContext();

        var created = await Sut(ctx).FollowPageAsync(Identity(), Guid.NewGuid());

        Assert.False(created);
        Assert.Equal(0, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task SignedInJoin_ToANamesList_StoresTheSignInNames()
    {
        var key = await SeedListAsync(nameCollection: DfE.CheckPerformanceData.Application.Notifications.NameCollection.Required);
        var identity = Identity() with { FirstName = "Zebedee", LastName = "Quennell" };
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(identity, key);

        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingList.Key == key);
        Assert.Equal("Zebedee", membership.FirstName);
        Assert.Equal("Quennell", membership.LastName);
    }

    [Fact]
    public async Task SignedInJoin_WithTypedNames_UsesThemOverBlankClaims()
    {
        // The sign-in claims for this identity carry no name at all — the case the names-only join
        // form exists for. The name typed on that form must be what gets stored.
        var key = await SeedListAsync(nameCollection: DfE.CheckPerformanceData.Application.Notifications.NameCollection.Required);
        var identity = Identity() with { FirstName = null, LastName = null };
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(identity, key, new SubscriberNames("Rosalind", "Okonkwo"));

        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingList.Key == key);
        Assert.Equal("Rosalind", membership.FirstName);
        Assert.Equal("Okonkwo", membership.LastName);
    }

    // A name from the sign-in claims passes the same rules as a typed name: letters, spaces,
    // hyphens, apostrophes and full stops, at most 50 characters. On a list that requires names, a
    // missing or refused name means the person is asked. On an optional list, a refused name is
    // left out.

    [Theory]
    [InlineData("Zebedee", null)]
    [InlineData(null, "Quennell")]
    [InlineData("Zebedee", " ")]
    public async Task SignedInJoin_RequiredNames_WithOneClaimNameMissing_AsksForNames_AndStoresNothing(
        string? first, string? last)
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        var identity = Identity() with { FirstName = first, LastName = last };
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(identity, key);

        Assert.Equal(JoinListResult.NamesNeeded, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
        Assert.Equal(0, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task SignedInJoin_RequiredNames_WithOneTypedNameMissing_AsksForNames()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(Identity(), key, new SubscriberNames("Zebedee", null));

        Assert.Equal(JoinListResult.NamesNeeded, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Theory]
    [InlineData("Zebedee2", "Quennell")]
    [InlineData("Zebedee", "<a href=x>Quennell</a>")]
    [InlineData("Zebedee", "ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ😀tail", "Quennell")]
    public async Task SignedInJoin_RequiredNames_WithAClaimNameTheRulesRefuse_AsksForNames(string first, string last)
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Required);
        var identity = Identity() with { FirstName = first, LastName = last };
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(identity, key);

        Assert.Equal(JoinListResult.NamesNeeded, result);
        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    [Fact]
    public async Task SignedInJoin_OptionalNames_LeavesOutAClaimNameTheRulesRefuse_AndKeepsTheOther()
    {
        var key = await SeedListAsync(nameCollection: NameCollection.Optional);
        var identity = Identity() with { FirstName = "  Zebedee  ", LastName = new string('Z', 80) };
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).JoinListAsync(identity, key);

        Assert.Equal(JoinListResult.Done, result);
        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingList.Key == key);
        Assert.Equal("Zebedee", membership.FirstName);
        Assert.Null(membership.LastName);
    }

    [Fact]
    public async Task SignedInJoin_ToANoneList_StoresNoNames()
    {
        var key = await SeedListAsync();
        var identity = Identity() with { FirstName = "Zebedee", LastName = "Quennell" };
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(identity, key);

        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingList.Key == key);
        Assert.Null(membership.FirstName);
        Assert.Null(membership.LastName);
    }

    [Fact]
    public async Task LeaveList_WorksEvenAfterTheListHasBeenClosed()
    {
        // Closing a list must never trap its members. People may always get out of something they
        // opted into, whatever state the list is in.
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.JoinListAsync(Identity(), key);

        var list = await ctx.MailingLists.SingleAsync(l => l.Key == key);
        list.IsActive = false;
        await ctx.SaveChangesAsync();

        await sut.LeaveListAsync(_userSub, key);

        Assert.Equal(0, await ctx.ListSubscriptions.CountAsync(s => s.MailingList.Key == key));
    }

    // ── Organisation segments ───────────────────────────────────────────────

    [Fact]
    public async Task JoiningAList_RecordsTheOrganisationUrnLaestabAndType()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var identity = Identity() with
        {
            OrganisationUrn = "100000", OrganisationLaestab = "933/4070", OrganisationTypeId = "11"
        };

        await Sut(ctx).JoinListAsync(identity, key);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Equal("100000", subscriber.OrganisationUrn);
        Assert.Equal("9334070", subscriber.OrganisationLaestab);
        Assert.Equal("11", subscriber.OrganisationTypeId);
    }

    [Fact]
    public async Task JoiningAgain_KeepsTheOrganisationSegmentsSignInStored()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.JoinListAsync(
            Identity() with { OrganisationUrn = "100000", OrganisationLaestab = "9331111", OrganisationTypeId = "11" },
            key);

        await sut.JoinListAsync(
            Identity() with { OrganisationUrn = "200000", OrganisationLaestab = "2012222", OrganisationTypeId = "28" },
            key);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        // Only sign-in replaces the snapshot; a later join runs on the session's older claims.
        Assert.Equal("100000", subscriber.OrganisationUrn);
        Assert.Equal("9331111", subscriber.OrganisationLaestab);
        Assert.Equal("11", subscriber.OrganisationTypeId);
    }

    [Fact]
    public async Task ABlankLaestab_IsStoredAsNull()
    {
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).JoinListAsync(Identity() with { OrganisationLaestab = "" }, key);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        Assert.Null(subscriber.OrganisationLaestab);
    }

    // ── Preferences ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetPreferences_ReturnsOnlyTheCallersOwnSubscriptions()
    {
        var mine = await SeedPageAsync("Mine");
        var theirs = await SeedPageAsync("Theirs");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), mine);
        await sut.FollowPageAsync(Identity(_otherSub), theirs);

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.True(preferences.HasAnySubscription);
        Assert.Equal("Mine", Assert.Single(preferences.Pages).Title);
    }

    [Fact]
    public async Task GetPreferences_ForSomebodyWithNoSubscriberRow_IsEmptyRatherThanNull()
    {
        await using var ctx = fixture.CreateContext();

        var preferences = await Sut(ctx).GetPreferencesAsync(_userSub);

        Assert.False(preferences.HasAnySubscription);
        Assert.Empty(preferences.Pages);
        Assert.Empty(preferences.Lists);
    }

    [Fact]
    public async Task GetPreferences_ForASuppressedSubscriber_ReportsSuppression()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);
        await ctx.Subscribers.Where(s => s.UserSub == _userSub)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.True(preferences.IsSuppressed);
        Assert.NotNull(preferences.SuppressedAtUtc);
    }

    [Fact]
    public async Task GetPreferences_ForASuppressedSubscriber_ReportsTheRowsStoredAddress()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);

        var changedAddress = $"changed-{Guid.NewGuid():N}@school.test";
        await ctx.Subscribers.Where(s => s.UserSub == _userSub)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow)
                .SetProperty(s => s.EmailNormalised, changedAddress));

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.Equal(changedAddress, preferences.SuppressedEmail);
    }

    [Fact]
    public async Task GetPreferences_ForAnUnsuppressedRowSharingASuppressedAddress_ReportsSuppression()
    {
        // Case 4: two DfE Sign-in accounts on one address, never merged. The caller's own row is
        // clean, but the address it shares with the other account is not — the pause has to follow
        // the address, or the person is told they are mailable when they are not.
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sharedEmail = Identity().Email.Trim().ToLowerInvariant();
        await sut.FollowPageAsync(Identity(), pageId);

        var otherAccountId = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = otherAccountId, UserSub = _otherSub, EmailNormalised = sharedEmail, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.True(preferences.IsSuppressed);
        Assert.Equal(sharedEmail, preferences.SuppressedEmail);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("permanent-failure")]
    [InlineData("repeated-temporary-failure")]
    public async Task GetPreferences_ReportsWhyTheAddressIsSuppressed(string reason)
    {
        // The preferences page words a manual turn-off differently from a bounce, so the reason
        // has to reach it intact.
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);

        var row = await ctx.Subscribers.SingleAsync(s => s.UserSub == _userSub);
        row.SuppressedAtUtc = DateTime.UtcNow;
        row.SuppressionReason = reason;
        await ctx.SaveChangesAsync();

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.True(preferences.IsSuppressed);
        Assert.Equal(reason, preferences.SuppressionReason);
    }

    [Fact]
    public async Task GetPreferences_ForAMailableSubscriber_IsNotSuppressed()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.False(preferences.IsSuppressed);
        Assert.Null(preferences.SuppressedAtUtc);
    }

    [Fact]
    public async Task GetPreferences_StillListsAPageAnEditorHasSinceDeleted()
    {
        // Otherwise the person keeps a subscription they cannot see and cannot cancel.
        var pageId = await SeedPageAsync("Deleted page");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);

        var node = await ctx.PageNodes.SingleAsync(p => p.Id == pageId);
        node.DeletedDate = DateTime.UtcNow;
        await ctx.SaveChangesAsync();

        var preferences = await sut.GetPreferencesAsync(_userSub);

        Assert.Equal("Deleted page", Assert.Single(preferences.Pages).Title);
    }

    // ── Stop everything ─────────────────────────────────────────────────────

    // The two deletes are one change. When the second fails, the first is undone, so the person is
    // never left with their pages gone and their lists still there.
    [Fact]
    public async Task UnsubscribeFromEverything_WhenTheListDeleteFails_KeepsThePageFollows()
    {
        var pageId = await SeedPageAsync();
        var key = await SeedListAsync();
        await using (var seed = fixture.CreateContext())
        {
            await Sut(seed).FollowPageAsync(Identity(), pageId);
            await Sut(seed).JoinListAsync(Identity(), key);
        }
        await using var ctx = fixture.CreateRetryingContext(new FailingCommand("DELETE FROM list_subscriptions"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut(ctx).UnsubscribeFromEverythingAsync(_userSub));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId));
    }

    private sealed class FailingCommand(string sqlStart)
        : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            command.CommandText.Contains(sqlStart, StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidOperationException("Injected failure")
                : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    [Fact]
    public async Task UnsubscribeFromEverything_RemovesBothKinds_ButKeepsTheSubscriberRow()
    {
        var pageId = await SeedPageAsync();
        var key = await SeedListAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);
        await sut.JoinListAsync(Identity(), key);

        var removed = await sut.UnsubscribeFromEverythingAsync(_userSub);

        Assert.Equal(2, removed);
        // The row survives: it carries suppression state and the record of what has been sent, and
        // deleting it would resurrect the person as a brand-new subscriber next time.
        Assert.Equal(1, await ctx.Subscribers.CountAsync(s => s.UserSub == _userSub));
    }

    [Fact]
    public async Task UnsubscribeFromEverything_LeavesOtherPeopleAlone()
    {
        var pageId = await SeedPageAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.FollowPageAsync(Identity(), pageId);
        await sut.FollowPageAsync(Identity(_otherSub), pageId);

        await sut.UnsubscribeFromEverythingAsync(_userSub);

        Assert.Equal(1, await ctx.PageSubscriptions.CountAsync(s => s.PageNodeId == pageId));
    }

}
