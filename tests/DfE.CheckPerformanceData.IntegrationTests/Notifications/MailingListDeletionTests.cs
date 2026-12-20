using System.Text.Json;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting a list hides it rather than destroying it: the row and its memberships stay for the
/// record, but the list disappears from every page and flow, and its key stays taken. One test per
/// place a list is read.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class MailingListDeletionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly string _userSub = $"dsi-{Guid.NewGuid():N}";
    private readonly string _email = $"deleted-list-{Guid.NewGuid():N}@school.test";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => s.EmailNormalised == _email || _subscriberIds.Contains(s.Id))
            .Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => _listIds.Contains(s.MailingListId)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private static MailingListAdminService Admin(PortalDbContext ctx) => new(ctx);

    private async Task<(Guid Id, string Key)> NewListAsync(string name = "Spring campaign")
    {
        await using var ctx = fixture.CreateContext();
        var key = $"del-{Guid.NewGuid():N}"[..28];
        var id = await Admin(ctx).CreateAsync(key, name, "About it", "admin");
        _listIds.Add(id!.Value);
        return (id.Value, key);
    }

    private async Task<Guid> AddMemberAsync(Guid listId, string? email = null, string? userSub = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = userSub, EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = userSub is null ? "Anonymous" : "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task DeleteAsync(Guid listId, string? userId = "admin-sub")
    {
        await using var ctx = fixture.CreateContext();
        await Admin(ctx).DeleteAsync(listId, userId);
    }

    private SubscriberIdentity Identity() => new()
    {
        UserSub = _userSub, Email = _email.ToUpperInvariant(), DisplayName = "Head Teacher",
        OrganisationName = "Test School", Ukprn = "10001234"
    };

    // ── The admin service ───────────────────────────────────────────────────

    [Fact]
    public async Task ADeletedList_IsGoneFromTheAdminLookups()
    {
        var (id, key) = await NewListAsync();
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();
        var sut = Admin(ctx);

        Assert.Null(await sut.GetAsync(id));
        Assert.Null(await sut.GetByKeyAsync(key));
        Assert.DoesNotContain(await sut.GetAllAsync(), l => l.Id == id);
    }

    [Fact]
    public async Task ADeletedList_StaysInTheDatabase_WithWhoDeletedIt_ButItsMembershipsGo()
    {
        var (id, _) = await NewListAsync();
        var subscriberId = await AddMemberAsync(id);
        await DeleteAsync(id, "admin-sub");
        await using var ctx = fixture.CreateContext();

        var row = await ctx.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Id == id);

        Assert.NotNull(row.DeletedAtUtc);
        Assert.Equal("admin-sub", row.DeletedBy);
        // The memberships hold names and nothing can send to a deleted list, so they are not kept.
        Assert.False(await ctx.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == id));
        Assert.True(await ctx.Subscribers.AnyAsync(s => s.Id == subscriberId));
    }

    [Fact]
    public async Task Deleting_RecordsEachRemovedMembership_AsAListDeletion_NotALeave()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id);
        await AddMemberAsync(id);

        await DeleteAsync(id);

        await using var ctx = fixture.CreateContext();
        var removed = await ctx.SubscriptionEvents
            .Where(e => e.MailingListId == id && e.Kind == "Removed").ToListAsync();
        Assert.Equal(2, removed.Count);
        Assert.All(removed, e => Assert.Equal(SubscriptionEventSources.ListDeleted, e.Source));
    }

    [Fact]
    public async Task Deleting_LeavesTheMembershipsOfOtherListsAlone()
    {
        var (id, _) = await NewListAsync();
        var (keptId, _) = await NewListAsync("Kept list");
        await AddMemberAsync(id);
        await AddMemberAsync(keptId);

        await DeleteAsync(id);

        await using var ctx = fixture.CreateContext();
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == keptId));
    }

    // A membership can still sit on a hidden list, for example one written before the list was
    // deleted by a request that was already in flight. Hidden directly, so these tests keep
    // checking the paths that must still reach such a row.
    private async Task HideListAsync(Guid listId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.Where(l => l.Id == listId)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.DeletedAtUtc, DateTime.UtcNow));
    }

    [Fact]
    public async Task ADeletedList_HasNoMembersToListOrExport()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id);
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();
        var sut = Admin(ctx);
        var all = new MailingListMemberFilter { Status = MailingListMemberStatus.All };

        Assert.Empty(await sut.GetMembersAsync(id, all));
        Assert.Equal(0, (await sut.GetMembersPageAsync(id, all, 1, 20)).Total);
    }

    [Fact]
    public async Task ADeletedListsKey_CannotBeReused()
    {
        var (id, key) = await NewListAsync();
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Admin(ctx).CreateAsync(key, "Another list", null, "admin"));
    }

    [Fact]
    public async Task Deleting_WritesAnAuditEntry_WithNameKeyAndMemberCount_AndNoAddress()
    {
        var (id, key) = await NewListAsync("Spring campaign");
        var email = $"audit-{Guid.NewGuid():N}@school.test";
        await AddMemberAsync(id, email);
        await AddMemberAsync(id);

        await DeleteAsync(id, "admin-sub");

        await using var ctx = fixture.CreateContext();
        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.EntityId == id.ToString() && a.Action == "MailingListDelete")
            .SingleAsync();
        Assert.Equal("admin-sub", entry.UserId);
        using var doc = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal(key, doc.RootElement.GetProperty("listKey").GetString());
        Assert.Equal("Spring campaign", doc.RootElement.GetProperty("listName").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("memberCount").GetInt32());
        Assert.DoesNotContain(email, entry.NewValues);
    }

    // A retried transaction must not write the audit entry twice or leave the memberships.
    [Fact]
    public async Task Deleting_WhenTheFirstCommitIsRetried_WritesOneAuditEntry_AndRemovesTheMemberships()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id);
        var interceptor = new FailFirstCommitInterceptor();

        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            await Admin(ctx).DeleteAsync(id, "admin-sub");
        }

        Assert.Equal(2, interceptor.Commits);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(a =>
            a.EntityType == "MailingList" && a.EntityId == id.ToString() && a.Action == "MailingListDelete"));
        Assert.False(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == id));
        Assert.NotNull((await verify.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Id == id)).DeletedAtUtc);
    }

    // The confirmation page carries the list's version. If somebody renamed or closed the list
    // since, the delete is refused and neither the list nor its members change.
    [Fact]
    public async Task Deleting_WithAStaleVersion_IsRefused_AndChangesNothing()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id);
        uint seen;
        await using (var read = fixture.CreateContext()) seen = await Admin(read).GetRowVersionAsync(id);
        await using (var other = fixture.CreateContext())
            await Admin(other).UpdateAsync(id, "Renamed meanwhile", null, "other-admin");

        await using (var ctx = fixture.CreateContext())
        {
            await Assert.ThrowsAsync<ConcurrencyConflictException>(
                () => Admin(ctx).DeleteAsync(id, "admin-sub", seen));
        }

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Id == id)).DeletedAtUtc);
        Assert.True(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == id));
        Assert.Equal(0, await verify.AuditEntries.CountAsync(a =>
            a.EntityId == id.ToString() && a.Action == "MailingListDelete"));
    }

    [Fact]
    public async Task Deleting_WithTheCurrentVersion_Deletes()
    {
        var (id, _) = await NewListAsync();
        uint seen;
        await using (var read = fixture.CreateContext()) seen = await Admin(read).GetRowVersionAsync(id);

        await using (var ctx = fixture.CreateContext()) await Admin(ctx).DeleteAsync(id, "admin-sub", seen);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.MailingLists.IgnoreQueryFilters().SingleAsync(l => l.Id == id)).DeletedAtUtc);
    }

    [Fact]
    public async Task DeletingAnUnknownOrAlreadyDeletedList_DoesNothing()
    {
        var (id, _) = await NewListAsync();
        await DeleteAsync(id);
        await DeleteAsync(id);
        await DeleteAsync(Guid.NewGuid());

        await using var ctx = fixture.CreateContext();
        Assert.Equal(1, await ctx.AuditEntries.CountAsync(
            a => a.EntityId == id.ToString() && a.Action == "MailingListDelete"));
    }

    // ── Public and subscriber-facing readers ────────────────────────────────

    [Fact]
    public async Task TheSubscriptionReader_NoLongerFindsADeletedList()
    {
        var (id, key) = await NewListAsync();
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();
        var reader = new SubscriptionReader(ctx);

        Assert.Null(await reader.GetListByKeyAsync(key));
        Assert.DoesNotContain(await reader.GetListsForEditorAsync(), l => l.Key == key);
    }

    [Fact]
    public async Task OpenSignup_TreatsADeletedListAsAnUnknownKey()
    {
        var (id, key) = await NewListAsync();
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();
        var sut = new OpenSignupService(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(Substitute.For<INotificationMailer>()),
            TestRateLimiter.For(ctx), new FakeSourceCheck(), Options.Create(new NotificationAbuseSettings()),
            NullLogger<OpenSignupService>.Instance,
            NoRules.Service());

        var outcome = await sut.RequestAsync(_email, key, $"client-{Guid.NewGuid():N}");

        Assert.Equal(OpenSignupOutcome.NoSuchList, outcome);
    }

    [Fact]
    public async Task JoiningADeletedList_JoinsNothing()
    {
        var (id, key) = await NewListAsync();
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();

        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).JoinListAsync(Identity(), key);

        Assert.False(await ctx.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == id));
    }

    [Fact]
    public async Task Preferences_NoLongerShowADeletedListMembership()
    {
        var (id, _) = await NewListAsync();
        var (keptId, _) = await NewListAsync("Kept list");
        var subscriberId = await AddMemberAsync(id, _email, _userSub);
        await using (var seed = fixture.CreateContext())
        {
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = keptId, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await DeleteAsync(id);

        await using var ctx = fixture.CreateContext();
        var preferences = await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).GetPreferencesAsync(_userSub);
        Assert.Equal("Kept list", Assert.Single(preferences.Lists).Name);
    }

    // ── Admin subscriber pages ──────────────────────────────────────────────

    [Fact]
    public async Task TheSubscriberDetail_NoLongerShowsADeletedListMembership()
    {
        var (id, _) = await NewListAsync();
        var subscriberId = await AddMemberAsync(id, _email);
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();

        var person = await new SubscriberDirectory(ctx).GetPersonAsync(subscriberId);

        Assert.Empty(person!.Lists.Items);
    }

    [Fact]
    public async Task TheSubscriberSearch_NoLongerCountsADeletedListMembership()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id, _email);
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();

        var page = await new SubscriberDirectory(ctx).SearchAsync(_email, 1, 20);

        Assert.Equal(0, Assert.Single(page.Rows).ListCount);
    }

    // ── Statistics ──────────────────────────────────────────────────────────

    [Fact]
    public async Task TheLargestListsStatistic_LeavesOutADeletedList()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id);
        await DeleteAsync(id);
        await using var ctx = fixture.CreateContext();

        var rows = await new NotificationStatsService(ctx).GetLargestListsAsync(500);

        Assert.DoesNotContain(rows, r => r.Id == id);
    }

    // ── Things that must still see the hidden rows ──────────────────────────

    [Fact]
    public async Task Erasure_StillRemovesMembershipsOnDeletedLists()
    {
        var (id, _) = await NewListAsync();
        var subscriberId = await AddMemberAsync(id, _email);
        await HideListAsync(id);
        await using var ctx = fixture.CreateContext();
        var sut = new SubscriberErasureService(ctx, TestRateLimiter.For(ctx));

        var preview = await sut.PreviewAsync(subscriberId);
        Assert.Equal(1, preview!.ListCount);

        var result = await sut.EraseAsync(subscriberId, keepBlocked: false, "admin-sub");

        Assert.Equal(ErasureResult.Erased, result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.SubscriberId == subscriberId));
    }

    [Fact]
    public async Task MergingTwoRowsOnTheSameDeletedList_KeepsOneMembership_AndDoesNotThrow()
    {
        var (id, _) = await NewListAsync();
        await AddMemberAsync(id, _email);
        await using (var seed = fixture.CreateContext())
        {
            var signedInId = Guid.NewGuid();
            _subscriberIds.Add(signedInId);
            seed.Subscribers.Add(new Subscriber
            {
                Id = signedInId, UserSub = _userSub, EmailNormalised = _email, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = signedInId, MailingListId = id, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await HideListAsync(id);
        await using var ctx = fixture.CreateContext();

        var outcome = await new SubscriberReconciler(ctx, NullLogger<SubscriberReconciler>.Instance)
            .ReconcileAsync(Identity());

        Assert.Equal(ReconcileOutcome.Merged, outcome);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.ListSubscriptions.IgnoreQueryFilters().CountAsync(s => s.MailingListId == id));
    }

    [Fact]
    public async Task UnsubscribingFromEverything_AlsoLeavesDeletedLists()
    {
        var (id, _) = await NewListAsync();
        var subscriberId = await AddMemberAsync(id, _email, _userSub);
        await HideListAsync(id);
        await using var ctx = fixture.CreateContext();

        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnsubscribeFromEverythingAsync(_userSub);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.SubscriberId == subscriberId));
    }

    private async Task<Guid> ConfirmLinkAsync(Guid subscriberId, Guid? pageNodeId = null, Guid? mailingListId = null)
    {
        await using var ctx = fixture.CreateContext();
        var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
            subscriberId, SubscriberTokenScope.ConfirmAddress, pageNodeId: pageNodeId, mailingListId: mailingListId);
        var hash = SubscriberTokenService.HashForLookup(token);
        return await ctx.SubscriberTokens.Where(t => t.TokenHash == hash).Select(t => t.Id).SingleAsync();
    }

    private async Task<bool> IsRevokedAsync(Guid tokenId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.Where(t => t.Id == tokenId).Select(t => t.RevokedAtUtc != null).SingleAsync();
    }

    [Fact]
    public async Task DeletingAList_RevokesTheConfirmLinksStillOutForIt()
    {
        var (id, _) = await NewListAsync();
        var (otherId, _) = await NewListAsync("Kept campaign");
        var member = await AddMemberAsync(id);
        var deletedListLink = await ConfirmLinkAsync(member, mailingListId: id);
        var otherListLink = await ConfirmLinkAsync(member, mailingListId: otherId);

        await DeleteAsync(id);

        Assert.True(await IsRevokedAsync(deletedListLink));
        Assert.False(await IsRevokedAsync(otherListLink));
    }
}
