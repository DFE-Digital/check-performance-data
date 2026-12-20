using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The unsubscribe capability. These tokens are the one thing in the service that grants an action
/// with no login, so the properties pinned here are the ones holding that up: the plaintext is never
/// stored, an invalid token is indistinguishable from an expired one, and a scoped token can only
/// remove the one thing it names.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberTokenServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _otherSubscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId,
            UserSub = $"dsi-{_subscriberId:N}",
            EmailNormalised = $"{_subscriberId:N}@school.test",
            Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _otherSubscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _otherSubscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.SubscriptionEvents.Where(e => e.SubscriberId == _subscriberId).ExecuteDeleteAsync();
    }

    private SubscriberTokenService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx, new Fixtures.StubSettingService());

    private async Task<Guid> SeedFollowedPageAsync(string title = "Followed page")
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"tok-test-{slug}", Title = title,
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, PageNodeId = id,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedJoinedListAsync(string name = "KS4 updates")
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"tok-test-{id:N}"[..30], Name = name,
            IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, MailingListId = id,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // Each page-change email mints one or two tokens. Auditing each mint would add thousands of
    // audit rows per send, in a table with no retention purge, and the send's own Queue entry is
    // the record. So a mint writes no automatic audit row.
    [Fact]
    public async Task Mint_WritesNoAutomaticAuditRow()
    {
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        await using var verify = fixture.CreateContext();
        var ids = await verify.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .Select(t => t.Id.ToString()).ToListAsync();
        Assert.NotEmpty(ids);
        Assert.False(await verify.AuditEntries.AnyAsync(
            a => a.EntityType == nameof(SubscriberToken) && ids.Contains(a.EntityId!)));
    }

    // A confirm link is one complete insert. Saved in two steps, a crash between them left a link
    // that looked live and had no expiry, which the purge never selects.
    [Fact]
    public async Task MintingAConfirmLink_IsOneSave_WithItsExpiryAndNames()
    {
        var expires = DateTime.UtcNow.AddDays(7);
        var pageId = await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var saves = 0;
        ctx.SavingChanges += (_, _) => saves++;

        var token = await ConfirmAddressToken.MintAsync(
            ctx, Sut(ctx), DateTime.UtcNow, TimeSpan.FromDays(7), _subscriberId, null, pageId,
            new SubscriberNames("Ada", "Lovelace"), CancellationToken.None, sourcePageNodeId: pageId);

        Assert.Equal(1, saves);
        await using var verify = fixture.CreateContext();
        var hash = SubscriberTokenService.HashForLookup(token);
        var row = await verify.SubscriberTokens.SingleAsync(t => t.TokenHash == hash);
        Assert.NotNull(row.ExpiresAtUtc);
        Assert.InRange(row.ExpiresAtUtc!.Value, expires.AddMinutes(-1), expires.AddMinutes(1));
        Assert.Equal("Ada", row.PendingFirstName);
        Assert.Equal("Lovelace", row.PendingLastName);
        Assert.Equal(pageId, row.PendingSourcePageNodeId);
    }

    // ── Tokens that are not unsubscribe links ───────────────────────────────

    // A preferences link or a confirmation link posted to the unsubscribe endpoint is not an
    // unsubscribe request. It stops nothing, and it is not marked used.
    [Theory]
    [InlineData(SubscriberTokenScope.ManagePreferences)]
    [InlineData(SubscriberTokenScope.ConfirmAddress)]
    public async Task ATokenThatIsNotAnUnsubscribeLink_IsNotAcceptedAsOne(SubscriberTokenScope scope)
    {
        var pageId = await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, scope, pageNodeId: pageId);

        Assert.Null(await Sut(ctx).DescribeAsync(token));
        // A fresh context: the bulk update does not touch rows the first one already tracks.
        await using var fresh = fixture.CreateContext();
        Assert.False(await Sut(fresh).RedeemAsync(token));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
        Assert.Null((await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == _subscriberId && t.Scope == scope.ToString())).UsedAtUtc);
    }

    // Only the four unsubscribe scopes, spelled exactly as stored, act as an unsubscribe link. A
    // scope this build does not know, or a mis-cased one, stops nothing.
    [Theory]
    [InlineData("SomeFutureScope")]
    [InlineData("confirmaddress")]
    [InlineData("unsubscribeall")]
    public async Task AStoredScopeOutsideTheUnsubscribeScopes_IsNotAcceptedAsAnUnsubscribeLink(string stored)
    {
        var pageId = await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.Scope, stored));

        await using var describe = fixture.CreateContext();
        Assert.Null(await Sut(describe).DescribeAsync(token));
        await using var redeem = fixture.CreateContext();
        Assert.False(await Sut(redeem).RedeemAsync(token));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
        Assert.Null((await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == _subscriberId)).UsedAtUtc);
    }

    // ── The token itself ────────────────────────────────────────────────────

    [Fact]
    public async Task TheStoredValueIsNeverTheTokenThatGoesInTheUrl()
    {
        await using var ctx = fixture.CreateContext();

        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var stored = await ctx.SubscriberTokens
            .Where(t => t.SubscriberId == _subscriberId)
            .Select(t => t.TokenHash)
            .SingleAsync();

        Assert.NotEqual(token, stored);
        Assert.DoesNotContain(token, stored);
        // SHA-256 as hex.
        Assert.Equal(64, stored.Length);
    }

    [Fact]
    public async Task TokensAreUrlSafeAndLongEnoughToBeUnguessable()
    {
        await using var ctx = fixture.CreateContext();

        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        // base64url of 32 bytes, unpadded: 43 characters, none of which need escaping in a URL.
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain('+', token);
        Assert.DoesNotContain('/', token);
        Assert.DoesNotContain('=', token);
    }

    [Fact]
    public async Task TwoMintedTokensDiffer()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        var second = await sut.MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        Assert.NotEqual(first, second);
    }

    // ── Describe ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Describe_NamesThePage()
    {
        var pageId = await SeedFollowedPageAsync("Exclusions guidance");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.NotNull(target);
        Assert.Equal("Exclusions guidance", target!.Description);
        Assert.False(target.AlreadyUnsubscribed);
    }

    [Fact]
    public async Task Describe_StillNamesAPageAnEditorHasDeleted()
    {
        var pageId = await SeedFollowedPageAsync("Deleted guidance");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        var node = await ctx.PageNodes.IgnoreQueryFilters().SingleAsync(p => p.Id == pageId);
        node.DeletedDate = DateTime.UtcNow;
        await ctx.SaveChangesAsync();

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.Equal("Deleted guidance", target!.Description);
    }

    [Fact]
    public async Task Describe_NamesTheList()
    {
        var listId = await SeedJoinedListAsync("KS4 results updates");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.Equal("KS4 results updates", target!.Description);
    }

    [Fact]
    public async Task Describe_ForAListWithABlankName_FallsBackToAGenericPhrase()
    {
        var listId = await SeedJoinedListAsync("   ");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.Equal("a mailing list you joined", target!.Description);
    }

    [Fact]
    public async Task Describe_ForAPageWithABlankTitle_FallsBackToAGenericPhrase()
    {
        var pageId = await SeedFollowedPageAsync("   ");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.Equal("a page you were following", target!.Description);
    }

    [Fact]
    public async Task Describe_ForUnsubscribeAll_NamesEveryPageAndList()
    {
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var target = await Sut(ctx).DescribeAsync(token);

        // The page reads "You will stop getting emails about <description>".
        Assert.Equal("every page you follow and every mailing list you joined", target!.Description);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-real-token")]
    public async Task Describe_ForAnythingInvalid_ReturnsNull(string rubbish)
    {
        // The caller renders one page for null, so unknown, revoked and expired are
        // indistinguishable to whoever is guessing.
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).DescribeAsync(rubbish));
    }

    [Fact]
    public async Task Describe_ForARevokedToken_ReturnsNull()
    {
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var row = await ctx.SubscriberTokens.SingleAsync(t => t.SubscriberId == _subscriberId);
        row.RevokedAtUtc = DateTime.UtcNow;
        await ctx.SaveChangesAsync();

        Assert.Null(await Sut(ctx).DescribeAsync(token));
    }

    [Fact]
    public async Task Describe_ForAnExpiredToken_ReturnsNull()
    {
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var row = await ctx.SubscriberTokens.SingleAsync(t => t.SubscriberId == _subscriberId);
        row.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await ctx.SaveChangesAsync();

        Assert.Null(await Sut(ctx).DescribeAsync(token));
    }

    // ── Expiry ──────────────────────────────────────────────────────────────

    private async Task<DateTime?> StoredExpiryAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, SubscriberTokenScope scope)
    {
        var name = scope.ToString();
        return await ctx.SubscriberTokens.AsNoTracking()
            .Where(t => t.SubscriberId == _subscriberId && t.Scope == name)
            .Select(t => t.ExpiresAtUtc).SingleAsync();
    }

    [Theory]
    [InlineData(SubscriberTokenScope.UnsubscribeAll)]
    [InlineData(SubscriberTokenScope.UnsubscribeList)]
    [InlineData(SubscriberTokenScope.UnsubscribePage)]
    [InlineData(SubscriberTokenScope.ManagePreferences)]
    public async Task Mint_ForAnEmailedLink_ExpiresTwelveMonthsAfterMinting(SubscriberTokenScope scope)
    {
        await using var ctx = fixture.CreateContext();
        var before = DateTime.UtcNow;

        await Sut(ctx).MintAsync(_subscriberId, scope);

        var expiry = await StoredExpiryAsync(ctx, scope);
        Assert.NotNull(expiry);
        Assert.InRange(expiry.Value, before.AddMonths(12), DateTime.UtcNow.AddMonths(12));
    }

    [Fact]
    public async Task Mint_UsesTheConfiguredNumberOfMonths()
    {
        var settings = NSubstitute.Substitute.For<DfE.CheckPerformanceData.Application.Settings.ISettingService>();
        settings.GetIntAsync(DfE.CheckPerformanceData.Application.Settings.SettingKeys.NotificationsLinkLifetimeMonths).Returns(3);
        await using var ctx = fixture.CreateContext();
        var before = DateTime.UtcNow;

        await new SubscriberTokenService(ctx, settings).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var expiry = await StoredExpiryAsync(ctx, SubscriberTokenScope.UnsubscribeAll);
        Assert.InRange(expiry!.Value, before.AddMonths(3), DateTime.UtcNow.AddMonths(3));
    }

    // A cleared or nonsense setting must not make links that never expire, or that are born dead.
    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public async Task Mint_WhenTheSettingIsNotPositive_UsesTwelveMonths(int months)
    {
        var settings = NSubstitute.Substitute.For<DfE.CheckPerformanceData.Application.Settings.ISettingService>();
        settings.GetIntAsync(DfE.CheckPerformanceData.Application.Settings.SettingKeys.NotificationsLinkLifetimeMonths).Returns(months);
        await using var ctx = fixture.CreateContext();
        var before = DateTime.UtcNow;

        await new SubscriberTokenService(ctx, settings).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var expiry = await StoredExpiryAsync(ctx, SubscriberTokenScope.UnsubscribeAll);
        Assert.InRange(expiry!.Value, before.AddMonths(12), DateTime.UtcNow.AddMonths(12));
    }

    // A setting saved before the ceiling existed, or written straight to the database, must not
    // make AddMonths throw on every send.
    [Fact]
    public async Task Mint_WhenTheSettingIsAbsurdlyLarge_UsesTheCeiling()
    {
        var settings = NSubstitute.Substitute.For<DfE.CheckPerformanceData.Application.Settings.ISettingService>();
        settings.GetIntAsync(DfE.CheckPerformanceData.Application.Settings.SettingKeys.NotificationsLinkLifetimeMonths).Returns(int.MaxValue);
        await using var ctx = fixture.CreateContext();
        var before = DateTime.UtcNow;

        await new SubscriberTokenService(ctx, settings).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var expiry = await StoredExpiryAsync(ctx, SubscriberTokenScope.UnsubscribeAll);
        Assert.InRange(expiry!.Value, before.AddMonths(120), DateTime.UtcNow.AddMonths(120));
    }

    // A confirm link has its own, much shorter life, set by whoever sends it.
    [Fact]
    public async Task Mint_ForAConfirmLink_LeavesTheExpiryToTheCaller()
    {
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.ConfirmAddress);

        Assert.Null(await StoredExpiryAsync(ctx, SubscriberTokenScope.ConfirmAddress));
    }

    [Fact]
    public async Task Redeem_ForAnExpiredToken_ReturnsFalseAndRemovesNothing()
    {
        var pageId = await SeedFollowedPageAsync("Kept");
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));

        // A fresh context: the bulk update does not change rows the first one already tracks.
        await using var fresh = fixture.CreateContext();
        Assert.False(await Sut(fresh).RedeemAsync(token));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
    }

    // ── Redeem ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Redeem_ForAPageScope_RemovesOnlyThatPage()
    {
        var dropped = await SeedFollowedPageAsync("Dropped");
        var kept = await SeedFollowedPageAsync("Kept");
        var listId = await SeedJoinedListAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: dropped);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == dropped));
        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == kept));
        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.MailingListId == listId));
    }

    // The removal and the used stamp are one unit. If the stamp cannot be saved, the removal is
    // undone, so a later firing of the same request still has the whole job to do.
    [Fact]
    public async Task Redeem_WhenTheUsedStampCannotBeSaved_RemovesNothing()
    {
        var pageId = await SeedFollowedPageAsync();
        await using var mint = fixture.CreateContext();
        var token = await Sut(mint).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        await using (var failing = fixture.CreateContext())
        {
            failing.SavingChanges += (_, _) => throw new InvalidOperationException("stamp failed");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Sut(failing).RedeemAsync(token));
        }

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(
            s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
        var hash = SubscriberTokenService.HashForLookup(token);
        Assert.Null(await verify.SubscriberTokens.Where(t => t.TokenHash == hash)
            .Select(t => t.UsedAtUtc).SingleAsync());
    }

    // Two requests for one link overlap. The second read the link as unused, then waited while the
    // first used it and the person joined the page again. It must read the link again once it has
    // the lock, find it used, and leave the new membership alone.
    [Fact]
    public async Task Redeem_ThatWaitsWhileTheLinkIsUsed_AndThePersonRejoins_KeepsTheMembership()
    {
        var pageId = await SeedFollowedPageAsync();
        await using var mint = fixture.CreateContext();
        var token = await Sut(mint).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
        var hash = SubscriberTokenService.HashForLookup(token);

        await using var holder = fixture.CreateContext();
        await using var tx = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync(
            $"UPDATE subscriber_tokens SET used_at_utc = now() WHERE token_hash = {hash}");

        await using var waiting = fixture.CreateContext();
        var redeem = Task.Run(() => Sut(waiting).RedeemAsync(token));
        await Task.Delay(1500);
        Assert.False(redeem.IsCompleted);

        // The first request has removed the follow and the person has followed again.
        await tx.CommitAsync();
        Assert.True(await redeem);

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.PageSubscriptions.AnyAsync(
            s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
    }

    [Fact]
    public async Task RedeemingAPageUnsubscribe_StopsThatPageForEveryRowWithTheSameAddress()
    {
        // An unsubscribe link has to stop email to the mailbox that clicked it, not just to the one
        // account the email happened to be sent for — the mailbox may follow the same page through
        // a second, duplicate row (two DfE Sign-in accounts sharing an address).
        var email = _subscriberId.ToString("N") + "-shared@school.test";
        await using (var seed = fixture.CreateContext())
        {
            await seed.Subscribers.Where(s => s.Id == _subscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, email));
        }
        var sharedPageId = await SeedFollowedPageAsync("Shared page");

        var otherAccountId = Guid.NewGuid();
        _otherSubscriberIds.Add(otherAccountId);
        var onlyForOtherAccountPageId = Guid.NewGuid();
        _pageIds.Add(onlyForOtherAccountPageId);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = otherAccountId, UserSub = $"dsi-{otherAccountId:N}", EmailNormalised = email,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            seed.PageNodes.Add(new PageNode
            {
                Id = onlyForOtherAccountPageId, Segment = onlyForOtherAccountPageId.ToString("N")[..12],
                Path = $"tok-test-other-{onlyForOtherAccountPageId:N}"[..40], Title = "Other account only page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            seed.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = otherAccountId, PageNodeId = sharedPageId,
                CreatedAtUtc = DateTime.UtcNow
            });
            seed.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = otherAccountId, PageNodeId = onlyForOtherAccountPageId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: sharedPageId);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == sharedPageId && s.SubscriberId == _subscriberId));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == sharedPageId && s.SubscriberId == otherAccountId));
        Assert.True(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == onlyForOtherAccountPageId && s.SubscriberId == otherAccountId));
    }

    // The list and "stop all" links end email to the mailbox that clicked them, the same as a page
    // link: a second account on the same address loses the same memberships.
    private async Task<Guid> SeedSecondAccountOnTheSameAddressAsync(Guid listId, Guid pageId)
    {
        var email = _subscriberId.ToString("N") + "-shared@school.test";
        var otherAccountId = Guid.NewGuid();
        _otherSubscriberIds.Add(otherAccountId);
        await using var seed = fixture.CreateContext();
        await seed.Subscribers.Where(s => s.Id == _subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, email));
        seed.Subscribers.Add(new Subscriber
        {
            Id = otherAccountId, UserSub = $"dsi-{otherAccountId:N}", EmailNormalised = email,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        seed.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = otherAccountId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
        });
        seed.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = otherAccountId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        return otherAccountId;
    }

    [Fact]
    public async Task RedeemingAListUnsubscribe_LeavesThatListForEveryRowWithTheSameAddress()
    {
        var listId = await SeedJoinedListAsync();
        var pageId = await SeedFollowedPageAsync();
        var otherAccountId = await SeedSecondAccountOnTheSameAddressAsync(listId, pageId);
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.MailingListId == listId));
        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == otherAccountId));
    }

    [Fact]
    public async Task RedeemingAnUnsubscribeAll_EndsEverythingForEveryRowWithTheSameAddress()
    {
        var listId = await SeedJoinedListAsync();
        var pageId = await SeedFollowedPageAsync();
        var otherAccountId = await SeedSecondAccountOnTheSameAddressAsync(listId, pageId);
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == otherAccountId));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == otherAccountId));
    }

    [Fact]
    public async Task RedeemingAPageUnsubscribe_LeavesOtherAddressesAlone()
    {
        var sharedPageId = await SeedFollowedPageAsync("Shared page");
        var otherAccountId = Guid.NewGuid();
        _otherSubscriberIds.Add(otherAccountId);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = otherAccountId, UserSub = $"dsi-{otherAccountId:N}",
                EmailNormalised = $"unrelated-{otherAccountId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            seed.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = otherAccountId, PageNodeId = sharedPageId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: sharedPageId);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == sharedPageId && s.SubscriberId == otherAccountId));
    }

    [Fact]
    public async Task Redeem_ForAListScope_RemovesOnlyThatList()
    {
        var pageId = await SeedFollowedPageAsync();
        var listId = await SeedJoinedListAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.MailingListId == listId));
        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId));
    }

    // Memberships of a deleted list are hidden by a query filter. An old unsubscribe link must
    // still remove them, so the person is not emailed again if the list is ever restored.
    private async Task DeleteListAsync(Guid listId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.Where(l => l.Id == listId)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.DeletedAtUtc, DateTime.UtcNow));
    }

    [Fact]
    public async Task Redeem_ForAListScope_StillRemovesTheMembershipOfADeletedList()
    {
        var listId = await SeedJoinedListAsync();
        await DeleteListAsync(listId);
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == listId));
    }

    [Fact]
    public async Task Redeem_ForAnAllScope_StillRemovesTheMembershipOfADeletedList()
    {
        var listId = await SeedJoinedListAsync();
        await DeleteListAsync(listId);
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == listId));
    }
    [Fact]
    public async Task Redeem_ForAnAllScope_RemovesEverything_ButKeepsTheSubscriber()
    {
        await SeedFollowedPageAsync();
        await SeedJoinedListAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId));
        Assert.True(await ctx.Subscribers.AnyAsync(s => s.Id == _subscriberId));
    }

    [Fact]
    public async Task Redeem_Twice_StillSucceeds()
    {
        // A mail client acting on List-Unsubscribe may fire the request more than once. Telling
        // somebody their unsubscribe link is invalid immediately after they used it is the failure
        // GOV.UK Notify's terms exist to prevent.
        await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        var sut = Sut(ctx);

        Assert.True(await sut.RedeemAsync(token));
        Assert.True(await sut.RedeemAsync(token));
    }

    // A used link reports success again, but removes nothing again. The person may have followed
    // the page again since. A mail client that re-fires List-Unsubscribe on the old email, or
    // somebody the email was forwarded to, must not end that new follow.
    [Fact]
    public async Task Redeem_AUsedPageLink_AfterTheFollowIsMadeAgain_KeepsTheNewFollow()
    {
        var pageId = await SeedFollowedPageAsync();
        string token;
        await using (var first = fixture.CreateContext())
        {
            token = await Sut(first).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
            Assert.True(await Sut(first).RedeemAsync(token));
        }
        await using (var refollow = fixture.CreateContext())
        {
            refollow.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = _subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await refollow.SaveChangesAsync();
        }

        await using var again = fixture.CreateContext();
        Assert.True(await Sut(again).RedeemAsync(token));

        Assert.True(await again.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId && s.SubscriberId == _subscriberId));
    }

    [Fact]
    public async Task Redeem_AUsedAllLink_AfterTheListIsJoinedAgain_KeepsTheNewMembership()
    {
        var listId = await SeedJoinedListAsync();
        string token;
        await using (var first = fixture.CreateContext())
        {
            token = await Sut(first).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
            Assert.True(await Sut(first).RedeemAsync(token));
        }
        await using (var rejoin = fixture.CreateContext())
        {
            rejoin.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = _subscriberId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            await rejoin.SaveChangesAsync();
        }

        await using var again = fixture.CreateContext();
        Assert.True(await Sut(again).RedeemAsync(token));

        Assert.True(await again.ListSubscriptions.AnyAsync(s => s.MailingListId == listId && s.SubscriberId == _subscriberId));
    }

    [Fact]
    public async Task Redeem_StampsUsedAtOnce_AndDescribeThenSaysAlreadyUnsubscribed()
    {
        await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);
        var sut = Sut(ctx);

        await sut.RedeemAsync(token);
        var firstStamp = await ctx.SubscriberTokens
            .Where(t => t.SubscriberId == _subscriberId).Select(t => t.UsedAtUtc).SingleAsync();
        await sut.RedeemAsync(token);
        var secondStamp = await ctx.SubscriberTokens
            .Where(t => t.SubscriberId == _subscriberId).Select(t => t.UsedAtUtc).SingleAsync();

        Assert.NotNull(firstStamp);
        // The first use is the one recorded; a replay must not move the timestamp.
        Assert.Equal(firstStamp, secondStamp);

        var target = await sut.DescribeAsync(token);
        Assert.True(target!.AlreadyUnsubscribed);
    }

    // ── The removal is counted ──────────────────────────────────────────────

    [Fact]
    public async Task RedeemingAPageToken_RecordsOneRemovedEvent_AsThePersonsOwnAction()
    {
        // A click on the link in the email is the person's own choice to leave. The statistics page
        // counts it as a leave only when the event has a source that is not excluded.
        var pageId = await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        await Sut(ctx).RedeemAsync(token);
        await Sut(ctx).RedeemAsync(token);

        var removed = Assert.Single(await ctx.SubscriptionEvents
            .Where(e => e.SubscriberId == _subscriberId && e.Kind == "Removed").ToListAsync());
        Assert.Equal("Page", removed.Target);
        Assert.Equal(pageId, removed.PageNodeId);
        Assert.Equal(SubscriptionEventSources.User, removed.Source);
    }

    [Fact]
    public async Task RedeemingAListToken_RecordsOneRemovedEvent_AsThePersonsOwnAction()
    {
        var listId = await SeedJoinedListAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(
            _subscriberId, SubscriberTokenScope.UnsubscribeList, mailingListId: listId);

        await Sut(ctx).RedeemAsync(token);
        await Sut(ctx).RedeemAsync(token);

        var removed = Assert.Single(await ctx.SubscriptionEvents
            .Where(e => e.SubscriberId == _subscriberId && e.Kind == "Removed").ToListAsync());
        Assert.Equal("List", removed.Target);
        Assert.Equal(listId, removed.MailingListId);
        Assert.Equal(SubscriptionEventSources.User, removed.Source);
    }

    [Fact]
    public async Task Redeem_ForAnUnknownToken_ReturnsFalseAndChangesNothing()
    {
        var pageId = await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).RedeemAsync("not-a-real-token"));

        Assert.True(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId));
    }

    [Fact]
    public async Task Redeem_CannotTouchAnotherSubscribersRows()
    {
        // The token names its own subscriber; there is no parameter to point it elsewhere. This pins
        // that a page-scoped token removes the subscription of its own subscriber only.
        var pageId = await SeedFollowedPageAsync();
        var otherId = Guid.NewGuid();

        await using var seed = fixture.CreateContext();
        seed.Subscribers.Add(new Subscriber
        {
            Id = otherId, UserSub = $"dsi-other-{otherId:N}",
            EmailNormalised = $"{otherId:N}@school.test", Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        seed.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = otherId, PageNodeId = pageId,
            CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();

        try
        {
            await using var ctx = fixture.CreateContext();
            var token = await Sut(ctx).MintAsync(
                _subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

            Assert.True(await Sut(ctx).RedeemAsync(token));

            Assert.True(await ctx.PageSubscriptions
                .AnyAsync(s => s.SubscriberId == otherId && s.PageNodeId == pageId));
            Assert.False(await ctx.PageSubscriptions
                .AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.PageSubscriptions.Where(s => s.SubscriberId == otherId).ExecuteDeleteAsync();
            await cleanup.Subscribers.Where(s => s.Id == otherId).ExecuteDeleteAsync();
        }
    }

    // ── The address a link was sent to ──────────────────────────────────────

    private async Task<Guid> SeedOtherFollowerAsync(string email, Guid pageId)
    {
        var id = Guid.NewGuid();
        _otherSubscriberIds.Add(id);
        await using var seed = fixture.CreateContext();
        seed.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        seed.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        return id;
    }

    private async Task MoveSubscriberAsync(string email)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, email));
    }

    [Fact]
    public async Task Mint_RecordsTheSubscribersAddressOnTheToken()
    {
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAll);

        var hash = SubscriberTokenService.HashForLookup(token);
        var stored = await ctx.SubscriberTokens.Where(t => t.TokenHash == hash).Select(t => t.EmailNormalised).SingleAsync();
        Assert.Equal($"{_subscriberId:N}@school.test", stored);
    }

    [Fact]
    public async Task Mint_ForASubscriberThatDoesNotExist_Throws_AndStoresNothing()
    {
        var missing = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sut(ctx).MintAsync(missing, SubscriberTokenScope.UnsubscribeAll));

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => t.SubscriberId == missing));
    }

    [Fact]
    public async Task Redeem_AfterAnAddressMove_ActsOnTheAddressTheLinkWasSentTo()
    {
        // An old mailbox's link must not stop mail at the new address.
        var oldAddress = $"{_subscriberId:N}@school.test";
        var newAddress = $"{_subscriberId:N}-new@school.test";
        var pageId = await SeedFollowedPageAsync("Moved page");
        var leftOnOldAddress = await SeedOtherFollowerAsync(oldAddress, pageId);
        var onNewAddress = await SeedOtherFollowerAsync(newAddress, pageId);
        string token;
        await using (var ctx = fixture.CreateContext())
        {
            token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
        }
        await MoveSubscriberAsync(newAddress);

        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await Sut(ctx).RedeemAsync(token));
        }

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == leftOnOldAddress));
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == onNewAddress));
    }

    [Fact]
    public async Task Redeem_ATokenMintedAfterAnAddressMove_ActsOnTheNewAddress()
    {
        var newAddress = $"{_subscriberId:N}-new@school.test";
        var pageId = await SeedFollowedPageAsync("Moved page");
        await MoveSubscriberAsync(newAddress);
        string token;
        await using (var ctx = fixture.CreateContext())
        {
            token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);
        }

        await using (var ctx = fixture.CreateContext())
        {
            Assert.True(await Sut(ctx).RedeemAsync(token));
        }

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.PageNodeId == pageId));
    }

    [Fact]
    public async Task Redeem_UnsubscribeAllPages_RemovesEveryPageFollow_AndKeepsLists()
    {
        var listId = await SeedJoinedListAsync();
        var pageId = await SeedFollowedPageAsync("First");
        var secondPageId = await SeedFollowedPageAsync("Second");
        var otherAccountId = await SeedSecondAccountOnTheSameAddressAsync(listId, pageId);
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAllPages);

        Assert.True(await Sut(ctx).RedeemAsync(token));

        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == pageId || s.PageNodeId == secondPageId));
        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == _subscriberId && s.MailingListId == listId));
        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == otherAccountId && s.MailingListId == listId));
    }

    [Fact]
    public async Task Describe_UnsubscribeAllPages_SaysEveryPageYouFollow()
    {
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAllPages);

        var target = await Sut(ctx).DescribeAsync(token);

        Assert.Equal(SubscriberTokenScope.UnsubscribeAllPages, target!.Scope);
        Assert.Equal("every page you follow", target.Description);
    }

    [Fact]
    public async Task Redeem_UnsubscribeAllPages_TwiceReportsAlreadyDone()
    {
        await SeedFollowedPageAsync();
        await using var ctx = fixture.CreateContext();
        var token = await Sut(ctx).MintAsync(_subscriberId, SubscriberTokenScope.UnsubscribeAllPages);
        var sut = Sut(ctx);

        Assert.True(await sut.RedeemAsync(token));
        Assert.True(await sut.RedeemAsync(token));

        var target = await sut.DescribeAsync(token);
        Assert.True(target!.AlreadyUnsubscribed);
    }
}
