using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The preferences page for a subscriber with no DfE Sign-in account. The link in their emails is
/// the only way in, so the token decides everything: it shows that subscriber's own pages and lists,
/// and it can stop each one, and nothing else.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class TokenPreferencesServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _otherSubscriberId = Guid.NewGuid();
    private readonly Guid _sameAddressSubscriberId = Guid.NewGuid();
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        foreach (var id in new[] { _subscriberId, _otherSubscriberId })
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, EmailNormalised = $"{id:N}@example.test", Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
        }
        // A DfE Sign-in account on the same mailbox as the token holder.
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _sameAddressSubscriberId, UserSub = $"dsi-{_sameAddressSubscriberId:N}",
            EmailNormalised = $"{_subscriberId:N}@example.test", Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = new[] { _subscriberId, _otherSubscriberId, _sameAddressSubscriberId };
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private static TokenPreferencesService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task<string> ManageTokenAsync(Guid? subscriberId = null)
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
            subscriberId ?? _subscriberId, SubscriberTokenScope.ManagePreferences);
    }

    private async Task<Guid> FollowAsync(string title, Guid? subscriberId = null, Guid? pageId = null, bool deleted = false)
    {
        await using var ctx = fixture.CreateContext();
        var id = pageId ?? Guid.NewGuid();
        if (pageId is null)
        {
            _pageIds.Add(id);
            var slug = id.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = id, Segment = slug, Path = $"prefs-{slug}", Title = title, PageType = "content",
                CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
                DeletedDate = deleted ? DateTime.UtcNow : null
            });
        }
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId ?? _subscriberId, PageNodeId = id, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> JoinAsync(string name, params Guid[] alsoJoined)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"prefs-{id:N}"[..30], Name = name, IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        foreach (var subscriberId in alsoJoined.Prepend(_subscriberId))
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = id, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Get_ListsTheHoldersOwnPagesAndLists_InTitleOrder()
    {
        var b = await FollowAsync("B guidance");
        var a = await FollowAsync("A guidance");
        await FollowAsync("Someone else's page", subscriberId: _otherSubscriberId);
        await FollowAsync("Deleted page", deleted: true);
        var list = await JoinAsync("KS4 updates");
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        var prefs = await Sut(ctx).GetAsync(token);

        Assert.NotNull(prefs);
        Assert.Equal([a, b], prefs.Pages.Select(p => p.Id));
        Assert.Equal("A guidance", prefs.Pages[0].Title);
        Assert.StartsWith("prefs-", prefs.Pages[0].Path);
        Assert.Equal(list, Assert.Single(prefs.Lists).Id);
        Assert.Equal("KS4 updates", prefs.Lists[0].Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-real-token")]
    public async Task Get_ForAnUnknownToken_IsNull(string token)
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).GetAsync(token));
    }

    // An unsubscribe link from one email must not open the whole preferences page.
    [Fact]
    public async Task Get_ForATokenWithAnotherPurpose_IsNull()
    {
        await using var ctx = fixture.CreateContext();
        var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        Assert.Null(await Sut(ctx).GetAsync(token));
        Assert.False(await Sut(ctx).StopPageAsync(token, Guid.NewGuid()));
    }

    [Fact]
    public async Task Get_ForARevokedToken_IsNull()
    {
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.RevokedAtUtc, DateTime.UtcNow));

        Assert.Null(await Sut(ctx).GetAsync(token));
    }

    // A new preferences link does not end the earlier ones: the email that carries it may not go
    // out. The earlier links end only when GOV.UK Notify accepts the email.
    [Fact]
    public async Task MintingAPreferencesToken_LeavesTheEarlierOnesLive_AndNothingElse()
    {
        var first = await ManageTokenAsync();
        var otherSubscriber = await ManageTokenAsync(_otherSubscriberId);
        string unsubscribe;
        await using (var ctx = fixture.CreateContext())
        {
            unsubscribe = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        }

        var second = await ManageTokenAsync();

        await using var read = fixture.CreateContext();
        Assert.NotNull(await Sut(read).GetAsync(first));
        Assert.NotNull(await Sut(read).GetAsync(second));
        Assert.NotNull(await Sut(read).GetAsync(otherSubscriber));
        Assert.Equal(1, await read.SubscriberTokens.CountAsync(t =>
            t.SubscriberId == _subscriberId && t.Scope == nameof(SubscriberTokenScope.UnsubscribeAll) && t.RevokedAtUtc == null));
        Assert.NotNull(unsubscribe);
        Assert.Equal(2, await read.SubscriberTokens.CountAsync(t =>
            t.SubscriberId == _subscriberId && t.Scope == nameof(SubscriberTokenScope.ManagePreferences)));
        Assert.Equal(2, await read.SubscriberTokens.CountAsync(t =>
            t.SubscriberId == _subscriberId && t.Scope == nameof(SubscriberTokenScope.ManagePreferences) && t.RevokedAtUtc == null));
    }

    private async Task SetExpiryAsync(DateTime expiresAtUtc)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.ExpiresAtUtc, expiresAtUtc));
    }

    private async Task RevokeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.RevokedAtUtc, DateTime.UtcNow));
    }

    [Fact]
    public async Task Get_ForAnExpiredToken_IsNull()
    {
        await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddSeconds(-1));
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).GetAsync(token));
    }

    [Fact]
    public async Task Get_ForATokenJustInsideItsExpiry_StillWorks()
    {
        var page = await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddMinutes(5));
        await using var ctx = fixture.CreateContext();

        Assert.Equal([page], (await Sut(ctx).GetAsync(token))!.Pages.Select(p => p.Id));
    }

    [Fact]
    public async Task StopPage_WithAnExpiredToken_ChangesNothing()
    {
        var page = await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddSeconds(-1));
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).StopPageAsync(token, page));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == page));
    }

    [Fact]
    public async Task StopPage_WithATokenJustInsideItsExpiry_StopsThePage()
    {
        var page = await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddMinutes(5));
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).StopPageAsync(token, page));

        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == page));
    }

    [Fact]
    public async Task LeaveList_WithAnExpiredToken_ChangesNothing()
    {
        var list = await JoinAsync("KS4 updates");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddSeconds(-1));
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).LeaveListAsync(token, list));

        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.MailingListId == list));
    }

    [Fact]
    public async Task LeaveList_WithATokenJustInsideItsExpiry_LeavesTheList()
    {
        var list = await JoinAsync("KS4 updates");
        var token = await ManageTokenAsync();
        await SetExpiryAsync(DateTime.UtcNow.AddMinutes(5));
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).LeaveListAsync(token, list));

        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.MailingListId == list));
    }

    [Fact]
    public async Task StopPage_WithARevokedToken_ChangesNothing()
    {
        var page = await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await RevokeAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).StopPageAsync(token, page));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == page));
    }

    [Fact]
    public async Task LeaveList_WithARevokedToken_ChangesNothing()
    {
        var list = await JoinAsync("KS4 updates");
        var token = await ManageTokenAsync();
        await RevokeAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).LeaveListAsync(token, list));

        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.MailingListId == list));
    }
    [Fact]
    public async Task StopPage_StopsThatPageForTheHolderOnly_AndTheLinkKeepsWorking()
    {
        var shared = await FollowAsync("Shared page");
        await FollowAsync("Shared page", subscriberId: _otherSubscriberId, pageId: shared);
        var kept = await FollowAsync("Kept page");
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).StopPageAsync(token, shared));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == shared));
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _otherSubscriberId && s.PageNodeId == shared));
        Assert.Equal([kept], (await Sut(verify).GetAsync(token))!.Pages.Select(p => p.Id));
    }

    [Fact]
    public async Task LeaveList_LeavesThatList()
    {
        var list = await JoinAsync("KS4 updates");
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).LeaveListAsync(token, list));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
    }

    // The person reading the email means "stop emailing me about this", whichever subscriber row
    // the link names. Another row on the same address, such as a DfE Sign-in account, stops too,
    // like the one-click unsubscribe link. A row on another address is left alone.
    [Fact]
    public async Task StopPage_StopsThatPageForEveryRowOnTheHoldersAddress()
    {
        var page = await FollowAsync("Shared page");
        await FollowAsync("Shared page", subscriberId: _sameAddressSubscriberId, pageId: page);
        await FollowAsync("Shared page", subscriberId: _otherSubscriberId, pageId: page);
        var kept = await FollowAsync("Kept page", subscriberId: _sameAddressSubscriberId);
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).StopPageAsync(token, page));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.PageNodeId == page
            && (s.SubscriberId == _subscriberId || s.SubscriberId == _sameAddressSubscriberId)));
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _otherSubscriberId && s.PageNodeId == page));
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _sameAddressSubscriberId && s.PageNodeId == kept));
    }

    [Fact]
    public async Task LeaveList_LeavesThatListForEveryRowOnTheHoldersAddress()
    {
        var list = await JoinAsync("KS4 updates", _sameAddressSubscriberId, _otherSubscriberId);
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).LeaveListAsync(token, list));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.MailingListId == list
            && (s.SubscriberId == _subscriberId || s.SubscriberId == _sameAddressSubscriberId)));
        Assert.True(await verify.ListSubscriptions.AnyAsync(s => s.MailingListId == list && s.SubscriberId == _otherSubscriberId));
    }

    [Fact]
    public async Task LeaveList_WithAnUnknownToken_ChangesNothing()
    {
        var list = await JoinAsync("KS4 updates", _sameAddressSubscriberId);
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).LeaveListAsync("not-a-real-token", list));

        Assert.Equal(2, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == list));
    }

    [Fact]
    public async Task StopPage_WithAnUnknownToken_ChangesNothing()
    {
        var page = await FollowAsync("Page");
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).StopPageAsync("not-a-real-token", page));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == page));
    }

    // Belt and braces over the revoke at sign-in: a link only ever opens a row with no DfE
    // Sign-in account, whatever happened to the row since the link was made.
    [Fact]
    public async Task Get_ForARowThatNowHasADfESignInAccount_IsNull()
    {
        await FollowAsync("Page");
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UserSub, $"dsi-{_subscriberId:N}"));

        Assert.Null(await Sut(ctx).GetAsync(token));
        Assert.False(await Sut(ctx).StopPageAsync(token, Guid.NewGuid()));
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

    // Stopping from the preferences page outranks a confirm link sent earlier, as an unsubscribe does.
    [Fact]
    public async Task LeaveList_RevokesTheAddressesConfirmLinkForThatList_Only()
    {
        var listId = await JoinAsync("Left list");
        var otherListId = await JoinAsync("Kept list");
        var leftLink = await ConfirmLinkAsync(_sameAddressSubscriberId, mailingListId: listId);
        var keptLink = await ConfirmLinkAsync(_subscriberId, mailingListId: otherListId);
        var token = await ManageTokenAsync();

        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await Sut(ctx).LeaveListAsync(token, listId));
        }

        Assert.True(await IsRevokedAsync(leftLink));
        Assert.False(await IsRevokedAsync(keptLink));
    }

    [Fact]
    public async Task StopPage_RevokesTheAddressesConfirmLinkForThatPage_Only()
    {
        var pageId = await FollowAsync("Stopped page");
        var otherPageId = await FollowAsync("Kept page");
        var stoppedLink = await ConfirmLinkAsync(_subscriberId, pageNodeId: pageId);
        var keptLink = await ConfirmLinkAsync(_subscriberId, pageNodeId: otherPageId);
        var strangersLink = await ConfirmLinkAsync(_otherSubscriberId, pageNodeId: pageId);
        var token = await ManageTokenAsync();

        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await Sut(ctx).StopPageAsync(token, pageId));
        }

        Assert.True(await IsRevokedAsync(stoppedLink));
        Assert.False(await IsRevokedAsync(keptLink));
        Assert.False(await IsRevokedAsync(strangersLink));
    }

    private async Task<string> CadenceOfAsync(Guid id)
    {
        await using var verify = fixture.CreateContext();
        return await verify.Subscribers.Where(s => s.Id == id).Select(s => s.DigestCadence).SingleAsync();
    }

    [Fact]
    public async Task SetCadence_WithAPreferencesToken_UpdatesThatSubscriber()
    {
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).SetCadenceAsync(token, "Weekly"));

        Assert.Equal("Weekly", await CadenceOfAsync(_subscriberId));
        Assert.Equal("Immediate", await CadenceOfAsync(_otherSubscriberId));
        Assert.Equal("Weekly", (await Sut(ctx).GetAsync(token))!.Cadence);
    }

    [Fact]
    public async Task SetCadence_UnknownValue_ChangesNothing()
    {
        var token = await ManageTokenAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync(token, "Hourly"));

        Assert.Equal("Immediate", await CadenceOfAsync(_subscriberId));
    }

    [Fact]
    public async Task SetCadence_WithAnUnsubscribeToken_IsRefused()
    {
        string token;
        await using (var mint = fixture.CreateContext())
            token = await new SubscriberTokenService(mint, new Fixtures.StubSettingService()).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync(token, "Daily"));

        Assert.Equal("Immediate", await CadenceOfAsync(_subscriberId));
    }

    [Fact]
    public async Task SetCadence_WithARevokedToken_IsRefused()
    {
        var token = await ManageTokenAsync();
        await using (var revoke = fixture.CreateContext())
            await revoke.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow));
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync(token, "Daily"));

        Assert.Equal("Immediate", await CadenceOfAsync(_subscriberId));
    }

    [Fact]
    public async Task SetCadence_WithAnUnknownToken_IsRefused()
    {
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).SetCadenceAsync("not-a-token", "Daily"));
    }
}
