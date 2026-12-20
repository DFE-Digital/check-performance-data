using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The only part of the module that can silently corrupt data, and the only part whose failure is
/// invisible until somebody receives two of everything or finds their unsubscribe link dead. Hence
/// the ratio of tests to code.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberReconcilerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _email = $"recon-{Guid.NewGuid():N}@school.test";
    private readonly string _sub = $"dsi-{Guid.NewGuid():N}";
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _sendIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => s.EmailNormalised == _email || s.UserSub == _sub).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private SubscriberReconciler Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, ILogger<SubscriberReconciler>? logger = null) =>
        new(ctx, logger ?? NullLogger<SubscriberReconciler>.Instance);

    private SubscriberIdentity Identity(string? sub = null) => new()
    {
        UserSub = sub ?? _sub,
        Email = _email.ToUpperInvariant(),
        DisplayName = "Head Teacher",
        OrganisationName = "Test School",
        Ukprn = "10001234"
    };

    private async Task<Guid> AnonymousAsync(
        bool confirmed = true, bool suppressed = false, DateTime? suppressionClearedAtUtc = null)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = null, EmailNormalised = _email, Origin = "Anonymous",
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null,
            SuppressionReason = suppressed ? SuppressionReasons.PermanentFailure : null,
            SuppressionClearedAtUtc = suppressionClearedAtUtc,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SignedInAsync(string? sub = null, DateTime? suppressionClearedAtUtc = null)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = sub ?? _sub, EmailNormalised = _email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressionClearedAtUtc = suppressionClearedAtUtc
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // ── Suppression follows the address, not the row ──────────────────────────

    [Fact]
    public async Task Reconcile_WhenSignInChangesTheStoredAddress_ClearsThatRowsSuppression_WithAnAuditAndNoAddress()
    {
        // The suppression is evidence against the OLD mailbox, not the person — a sign-in that
        // moves the row onto a different address is not asking the new one to inherit a bounce it
        // never had.
        var id = Guid.NewGuid();
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = oldEmail, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.PermanentFailure
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal(_email, row.EmailNormalised);
        Assert.Null(row.SuppressedAtUtc);
        Assert.Null(row.SuppressionReason);
        Assert.NotNull(row.SuppressionClearedAtUtc);

        var audit = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.EntityId == id.ToString() && a.Action == "Unsuppress");
        Assert.DoesNotContain('@', audit.OldValues ?? string.Empty);
        Assert.DoesNotContain('@', audit.NewValues ?? string.Empty);
    }

    // A confirm link proves only the mailbox it was emailed to. After a sign-in moves the row to a
    // new address, a click in the old mailbox must not join anything for the new one. A link
    // minted while the row is on the new address stays live.
    [Fact]
    public async Task SignInAddressChange_RevokesConfirmLinksEmailedToTheOldAddress()
    {
        var id = Guid.NewGuid();
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = oldEmail, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        string confirm, unsubscribe;
        await using (var mint = fixture.CreateContext())
        {
            var tokens = new SubscriberTokenService(mint, new Fixtures.StubSettingService());
            confirm = await tokens.MintAsync(id, SubscriberTokenScope.ConfirmAddress);
            unsubscribe = await tokens.MintAsync(id, SubscriberTokenScope.UnsubscribeAll);
        }

        await using (var ctx = fixture.CreateContext()) await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var confirmHash = SubscriberTokenService.HashForLookup(confirm);
        var unsubscribeHash = SubscriberTokenService.HashForLookup(unsubscribe);
        Assert.NotNull((await verify.SubscriberTokens.SingleAsync(t => t.TokenHash == confirmHash)).RevokedAtUtc);
        Assert.Null((await verify.SubscriberTokens.SingleAsync(t => t.TokenHash == unsubscribeHash)).RevokedAtUtc);

        // A second sign-in on the same address revokes nothing new.
        string fresh;
        await using (var mint = fixture.CreateContext())
        {
            fresh = await new SubscriberTokenService(mint, new Fixtures.StubSettingService()).MintAsync(id, SubscriberTokenScope.ConfirmAddress);
        }
        await using (var ctx = fixture.CreateContext()) await Sut(ctx).ReconcileAsync(Identity());
        await using var again = fixture.CreateContext();
        var freshHash = SubscriberTokenService.HashForLookup(fresh);
        Assert.Null((await again.SubscriberTokens.SingleAsync(t => t.TokenHash == freshHash)).RevokedAtUtc);
    }

    [Fact]
    public async Task SignInAddressChange_KeepsAManualTurnOff()
    {
        // A manual turn-off is not evidence about either address — someone asked not to be
        // emailed, and a sign-in moving the row must not silently restore their mail.
        var id = Guid.NewGuid();
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = oldEmail, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.Manual
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal(_email, row.EmailNormalised);
        Assert.NotNull(row.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.Manual, row.SuppressionReason);
    }

    [Fact]
    public async Task SignInAddressChange_StillClearsABounceSuppression()
    {
        var id = Guid.NewGuid();
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = oldEmail, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.RepeatedTemporaryFailure
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Null(row.SuppressedAtUtc);
        Assert.Null(row.SuppressionReason);
    }

    [Fact]
    public async Task Reconcile_WhenTheAddressDoesNotChange_LeavesAnExistingSuppressionAlone()
    {
        var id = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = _email, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.PermanentFailure
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.NotNull(row.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.PermanentFailure, row.SuppressionReason);
    }

    [Fact]
    public async Task Reconcile_WhenTheNewAddressIsAlsoKnownBad_TheMergeReSuppressesWithItsOwnAudit()
    {
        // The signed-in row is suppressed on its old address. The sign-in reports the new address,
        // which an anonymous row already holds — and that anonymous row is itself suppressed. The
        // clear (evidence the new address is fine) and the merge (evidence it is not) land in the
        // same transaction; the audit trail must show both, not end on a bare "lifted" that is no
        // longer true by the time the transaction commits.
        var id = Guid.NewGuid();
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = oldEmail, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.PermanentFailure
            });
            await seed.SaveChangesAsync();
        }
        await AnonymousAsync(suppressed: true);

        await using var ctx = fixture.CreateContext();
        var outcome = await Sut(ctx).ReconcileAsync(Identity());
        Assert.Equal(ReconcileOutcome.Merged, outcome);

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal(_email, row.EmailNormalised);
        Assert.NotNull(row.SuppressedAtUtc);

        // Refresh also touches unrelated fields (display name, organisation), which draws the
        // context's own blanket per-entity "Update" audit alongside the two below — irrelevant
        // here, so the two suppression-specific actions are what this asserts against, not
        // "whichever audit row has the latest timestamp" (several of these share one transaction's
        // clock reading and are not reliably orderable against each other).
        var audits = await verify.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.EntityId == id.ToString()
                     && (a.Action == "Unsuppress" || a.Action == "Suppress"))
            .ToListAsync();
        Assert.Contains(audits, a => a.Action == "Unsuppress");
        var suppress = Assert.Single(audits, a => a.Action == "Suppress");
        Assert.DoesNotContain('@', suppress.NewValues ?? string.Empty);
    }

    private async Task<Guid> SeedSendAsync()
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", Subject = "Recon test send",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        return sendId;
    }

    private async Task<Guid> SendRecipientAsync(Guid sendId, Guid subscriberId)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = id, NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Sent", CreatedAtUtc = DateTime.UtcNow, SentAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SendRecipientWithStatusAsync(
        Guid sendId, Guid subscriberId, string status, string? skipReason = null, string? sentToEmail = null)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = id, NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = status, SkipReason = skipReason, SentToEmail = sentToEmail, CreatedAtUtc = DateTime.UtcNow,
            SentAtUtc = status == "Sent" ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> JoinListAsync(Guid subscriberId)
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"recon-{listId:N}"[..30], Name = "List",
            IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return listId;
    }

    // A confirmed anonymous row can follow a page (it clicked the link in a confirmation email).
    private async Task<Guid> FollowPageAsync(Guid subscriberId, Guid? pageId = null)
    {
        await using var ctx = fixture.CreateContext();
        var id = pageId ?? Guid.NewGuid();
        if (pageId is null)
        {
            _pageIds.Add(id);
            var slug = id.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = id, Segment = slug, Path = $"recon-{slug}", Title = "Recon page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
        }
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = id, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // ── Page follows move with the identity ─────────────────────────────────

    [Fact]
    public async Task Reconcile_Claim_KeepsThePagesTheAnonymousRowFollows()
    {
        var anonId = await AnonymousAsync();
        var pageId = await FollowPageAsync(anonId);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var follow = await verify.PageSubscriptions.SingleAsync(s => s.PageNodeId == pageId);
        var owner = await verify.Subscribers.SingleAsync(s => s.Id == follow.SubscriberId);
        Assert.Equal(_sub, owner.UserSub);
    }

    [Fact]
    public async Task Reconcile_Merge_RePointsTheAnonymousRowsPageFollows_AndDropsAPageBothFollow()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var onlyAnon = await FollowPageAsync(anonId);
        var both = await FollowPageAsync(mineId);
        await FollowPageAsync(anonId, both);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonId));
        Assert.Equal(mineId, (await verify.PageSubscriptions.SingleAsync(s => s.PageNodeId == onlyAnon)).SubscriberId);
        Assert.Equal(mineId, (await verify.PageSubscriptions.SingleAsync(s => s.PageNodeId == both)).SubscriberId);
    }

    // Items a person is waiting on for a page both rows follow must survive the merge: the
    // absorbed row's follow is dropped, and its item moves to the follow that stays.
    private async Task<(Guid SendId, Guid AnonItem, Guid? MineItem)> SeedHeldItemsAsync(
        Guid mineId, Guid anonId, Guid pageId, bool survivorAlsoHeld)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "Held", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var anonSub = await ctx.PageSubscriptions.SingleAsync(s => s.SubscriberId == anonId && s.PageNodeId == pageId);
        var mineSub = await ctx.PageSubscriptions.SingleAsync(s => s.SubscriberId == mineId && s.PageNodeId == pageId);
        var anonItem = new NotificationDigestItem
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, PageSubscriptionId = anonSub.Id, CreatedAtUtc = DateTime.UtcNow
        };
        ctx.NotificationDigestItems.Add(anonItem);
        NotificationDigestItem? mineItem = null;
        if (survivorAlsoHeld)
        {
            mineItem = new NotificationDigestItem
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, PageSubscriptionId = mineSub.Id, CreatedAtUtc = DateTime.UtcNow
            };
            ctx.NotificationDigestItems.Add(mineItem);
        }
        await ctx.SaveChangesAsync();
        return (sendId, anonItem.Id, mineItem?.Id);
    }

    [Fact]
    public async Task Merge_DuplicateFollow_MovesTheItemToTheSurvivor()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var both = await FollowPageAsync(mineId);
        await FollowPageAsync(anonId, both);
        var (sendId, anonItem, _) = await SeedHeldItemsAsync(mineId, anonId, both, survivorAlsoHeld: false);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var item = await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == sendId);
        Assert.Equal(anonItem, item.Id);
        var follow = await verify.PageSubscriptions.SingleAsync(s => s.Id == item.PageSubscriptionId);
        Assert.Equal(mineId, follow.SubscriberId);
    }

    [Fact]
    public async Task Merge_DuplicateFollow_WhenTheSurvivorIsAlreadyHeld_KeepsOneItem()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var both = await FollowPageAsync(mineId);
        await FollowPageAsync(anonId, both);
        var (sendId, _, mineItem) = await SeedHeldItemsAsync(mineId, anonId, both, survivorAlsoHeld: true);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var item = await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == sendId);
        Assert.Equal(mineItem, item.Id);
    }

    // ── Preferences links stop when the row gets a DfE Sign-in account ─────

    private async Task<string> ManageTokenAsync(Guid subscriberId)
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
    }

    // The preferences link was for somebody with no account. Once the row belongs to an account,
    // the link would show and change that account's subscriptions, so it stops working.
    [Fact]
    public async Task Reconcile_Claim_RevokesThePreferencesLinks()
    {
        var anonId = await AnonymousAsync();
        await FollowPageAsync(anonId);
        var token = await ManageTokenAsync(anonId);

        await using (var ctx = fixture.CreateContext())
            await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.Null(await new TokenPreferencesService(verify).GetAsync(token));
        Assert.NotNull((await verify.SubscriberTokens.SingleAsync(t => t.Scope == "ManagePreferences" && t.SubscriberId == anonId)).RevokedAtUtc);
    }

    [Fact]
    public async Task Reconcile_Merge_RevokesThePreferencesLinks_ButKeepsUnsubscribeLinks()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var pageId = await FollowPageAsync(anonId);
        var manage = await ManageTokenAsync(anonId);
        string unsubscribe;
        await using (var mint = fixture.CreateContext())
            unsubscribe = await new SubscriberTokenService(mint, new Fixtures.StubSettingService()).MintAsync(anonId, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

        await using (var ctx = fixture.CreateContext())
            await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.Null(await new TokenPreferencesService(verify).GetAsync(manage));
        Assert.NotNull(await new SubscriberTokenService(verify, new Fixtures.StubSettingService()).DescribeAsync(unsubscribe));
    }

    // ── Case 0 — nothing to do ──────────────────────────────────────────────

    [Fact]
    public async Task SigningIn_WithNoSubscriberRow_CreatesNone()
    {
        // Most people who sign in never subscribe to anything. A row per login would make this the
        // service's largest store of personal data in exchange for nothing.
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).ReconcileAsync(Identity());

        Assert.Equal(ReconcileOutcome.NothingToDo, outcome);
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.EmailNormalised == _email));
    }

    // ── Case 1 — claim ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnAnonymousRowForTheSameAddress_IsClaimedRatherThanDuplicated()
    {
        var anonId = await AnonymousAsync();
        var listId = await JoinListAsync(anonId);
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).ReconcileAsync(Identity());

        Assert.Equal(ReconcileOutcome.Claimed, outcome);
        var rows = await ctx.Subscribers.Where(s => s.EmailNormalised == _email).ToListAsync();
        var only = Assert.Single(rows);
        Assert.Equal(anonId, only.Id);
        Assert.Equal(_sub, only.UserSub);
        Assert.Equal("Test School", only.OrganisationName);
        // Memberships survive: the person keeps what they signed up for.
        Assert.True(await ctx.ListSubscriptions
            .AnyAsync(s => s.SubscriberId == anonId && s.MailingListId == listId));
    }

    [Fact]
    public async Task Claiming_ActuallyPersists_VisibleFromAFreshContext()
    {
        // Every other claim test in this file reads back through the same context the claim ran
        // on, which EF's identity map serves from the tracked in-memory instance regardless of
        // whether anything was ever written to the database. A fresh context has no tracked
        // instance to fall back on, so this is the one check that proves the row on disk changed.
        var anonId = await AnonymousAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ReconcileAsync(Identity());
            Assert.Equal(ReconcileOutcome.Claimed, outcome);
        }

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == anonId);
        Assert.Equal(_sub, row.UserSub);
    }

    [Fact]
    public async Task Claiming_KeepsTheConfirmationTime_AndTheOrigin()
    {
        var anonId = await AnonymousAsync();
        DateTime? before;
        string origin;
        await using (var seed = fixture.CreateContext())
        {
            var anon = await seed.Subscribers.SingleAsync(s => s.Id == anonId);
            before = anon.ConfirmedAtUtc;
            origin = anon.Origin;
        }
        Assert.NotNull(before);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == anonId);
        Assert.Equal(before, row.ConfirmedAtUtc);
        Assert.Equal(origin, row.Origin);
    }

    [Fact]
    public async Task Claiming_WritesOneClaimAuditEntry_WithNoAddressInIt()
    {
        var anonId = await AnonymousAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var claim = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.EntityId == anonId.ToString() && a.Action == "ClaimSubscriber");
        Assert.Equal(_sub, claim.UserId);
        Assert.DoesNotContain('@', claim.OldValues ?? string.Empty);
        Assert.DoesNotContain('@', claim.NewValues ?? string.Empty);
    }

    [Fact]
    public async Task Refreshing_AnExistingRow_WritesNoClaimAuditEntry()
    {
        var id = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = _sub, EmailNormalised = _email, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.AuditEntries.AnyAsync(
            a => a.EntityId == id.ToString() && a.Action == "ClaimSubscriber"));
    }

    [Fact]
    public async Task ClaimingAnUnconfirmedRow_ConfirmsIt()
    {
        // Signing in proves the address at least as well as clicking a link we emailed to it.
        var anonId = await AnonymousAsync(confirmed: false);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity());

        var row = await ctx.Subscribers.SingleAsync(s => s.Id == anonId);
        Assert.NotNull(row.ConfirmedAtUtc);
    }

    [Fact]
    public async Task ClaimingKeepsLiveUnsubscribeTokensWorking()
    {
        var anonId = await AnonymousAsync();
        await using var ctx = fixture.CreateContext();
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var token = await tokens.MintAsync(anonId, SubscriberTokenScope.UnsubscribeAll);

        await Sut(ctx).ReconcileAsync(Identity());

        // A dead List-Unsubscribe link is exactly what GOV.UK Notify's terms allow them to stop a
        // service over, so a claim must never revoke one.
        Assert.NotNull(await tokens.DescribeAsync(token));
    }

    // ── A "keep blocked" row left by an erasure ─────────────────────────────

    // The bare, suppressed row that an erasure leaves when the person asked never to be contacted
    // again. It has no subject, so the reconciler sees it as an anonymous row on the address.
    private async Task<Guid> BlockedAsync()
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = null, EmailNormalised = _email, Origin = "Blocked",
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = SuppressionReasons.Manual,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SignedInElsewhereAsync(string email)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = _sub, EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task AssertBlockedRowUnchangedAsync(Guid blockedId)
    {
        await using var verify = fixture.CreateContext();
        var row = await verify.Subscribers.SingleAsync(s => s.Id == blockedId);
        Assert.Null(row.UserSub);
        Assert.Equal("Blocked", row.Origin);
        Assert.Equal(_email, row.EmailNormalised);
        Assert.NotNull(row.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.Manual, row.SuppressionReason);
    }

    private async Task<UnsuppressOutcome> TryLiftAsync(Guid subscriberId)
    {
        await using var ctx = fixture.CreateContext();
        return (await new SuppressionService(ctx).UnsuppressAsync(subscriberId, "admin-sub")).Outcome;
    }

    [Fact]
    public async Task Claim_LeavesABlockedRowAlone_AndTheAccountsOwnRowIsStillSuppressed()
    {
        var blockedId = await BlockedAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ReconcileAsync(Identity());
            Assert.Equal(ReconcileOutcome.NothingToDo, outcome);
        }

        await AssertBlockedRowUnchangedAsync(blockedId);

        // The account gets a fresh row of its own when it first subscribes.
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"recon-{listId:N}"[..30];
        await using (var ctx = fixture.CreateContext())
        {
            ctx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = "List", IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).JoinListAsync(Identity(), listKey);
        }

        await using var verify = fixture.CreateContext();
        var fresh = await verify.Subscribers.SingleAsync(s => s.UserSub == _sub);
        Assert.NotEqual(blockedId, fresh.Id);
        Assert.Equal(_email, fresh.EmailNormalised);
        // Suppression is per address, so the blocked row still stops every email to the account.
        Assert.True(await verify.Subscribers
            .AnyAsync(s => s.EmailNormalised == _email && s.SuppressedAtUtc != null));
        Assert.Equal(UnsuppressOutcome.RefusedBlocked, await TryLiftAsync(fresh.Id));
        Assert.Equal(UnsuppressOutcome.RefusedBlocked, await TryLiftAsync(blockedId));
    }

    [Fact]
    public async Task Merge_OfAnAccountOnTheBlockedAddress_KeepsTheBlockedRow()
    {
        var blockedId = await BlockedAsync();
        var mineId = await SignedInAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ReconcileAsync(Identity());
            Assert.Equal(ReconcileOutcome.Refreshed, outcome);
        }

        await AssertBlockedRowUnchangedAsync(blockedId);
        Assert.Equal(UnsuppressOutcome.RefusedBlocked, await TryLiftAsync(mineId));
    }

    [Fact]
    public async Task Refresh_OntoTheBlockedAddress_KeepsTheBlockedRow_AndTheLiftIsRefused()
    {
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        var blockedId = await BlockedAsync();
        var mineId = await SignedInElsewhereAsync(oldEmail);
        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ReconcileAsync(Identity());
            Assert.Equal(ReconcileOutcome.Refreshed, outcome);
        }

        await AssertBlockedRowUnchangedAsync(blockedId);
        await using var verify = fixture.CreateContext();
        var mine = await verify.Subscribers.SingleAsync(s => s.Id == mineId);
        Assert.Equal(_email, mine.EmailNormalised);
        // The suppression stays on the blocked address and is not copied onto the account's row.
        Assert.Null(mine.SuppressedAtUtc);
        Assert.Equal(UnsuppressOutcome.RefusedBlocked, await TryLiftAsync(mineId));
    }

    [Fact]
    public async Task Refresh_OffTheBlockedAddress_LeavesTheBlockedRowBehind()
    {
        var newEmail = $"new-{Guid.NewGuid():N}@school.test";
        var blockedId = await BlockedAsync();
        var mineId = await SignedInAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ReconcileAsync(Identity() with { Email = newEmail });
            Assert.Equal(ReconcileOutcome.Refreshed, outcome);
        }

        await AssertBlockedRowUnchangedAsync(blockedId);
        await using var verify = fixture.CreateContext();
        var mine = await verify.Subscribers.SingleAsync(s => s.Id == mineId);
        Assert.Equal(newEmail, mine.EmailNormalised);
        Assert.Null(mine.SuppressedAtUtc);
        Assert.False(await verify.Subscribers
            .AnyAsync(s => s.EmailNormalised == newEmail && s.SuppressedAtUtc != null));
    }

    // ── Case 3 — merge ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnAnonymousRow_IsFoldedIntoAnExistingSignedInRow()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var anonList = await JoinListAsync(anonId);
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).ReconcileAsync(Identity());

        Assert.Equal(ReconcileOutcome.Merged, outcome);
        Assert.Single(await ctx.Subscribers.Where(s => s.EmailNormalised == _email).ToListAsync());
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.Id == anonId));
        // The membership moved rather than being destroyed with the row.
        Assert.True(await ctx.ListSubscriptions
            .AnyAsync(s => s.SubscriberId == mineId && s.MailingListId == anonList));
    }

    [Fact]
    public async Task MergedSubscriberDelete_AuditHasNoAddress()
    {
        // The absorbed row is deleted by the merge; the automatic audit sees that Delete and must
        // not write the row's address or name into an entry nothing can ever remove.
        await SignedInAsync();
        var anonId = await AnonymousAsync();
        await using (var seed = fixture.CreateContext())
        {
            await seed.Subscribers.Where(s => s.Id == anonId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.DisplayName, "Zebedee Quennell"));
        }

        await using var ctx = fixture.CreateContext();
        Assert.Equal(ReconcileOutcome.Merged, await Sut(ctx).ReconcileAsync(Identity()));

        await using var verify = fixture.CreateContext();
        var audit = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.EntityId == anonId.ToString() && a.Action == "Delete");
        var stored = (audit.OldValues ?? string.Empty) + (audit.NewValues ?? string.Empty);
        Assert.NotEmpty(stored);
        Assert.DoesNotContain('@', stored);
        Assert.DoesNotContain("Zebedee", stored);
        Assert.DoesNotContain(_email, stored, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MergingRePointsTokensInsteadOfRevokingThem()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        await using var ctx = fixture.CreateContext();
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var token = await tokens.MintAsync(anonId, SubscriberTokenScope.UnsubscribeAll);

        await Sut(ctx).ReconcileAsync(Identity());

        Assert.NotNull(await tokens.DescribeAsync(token));
        var row = await ctx.SubscriberTokens.SingleAsync(t => t.SubscriberId == mineId);
        Assert.NotNull(row);
    }

    [Fact]
    public async Task MergingDropsADuplicateMembershipRatherThanViolatingTheUniqueIndex()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();

        // Both rows on the same list — the collision a naive merge would crash on.
        var listId = await JoinListAsync(mineId);
        await using (var seed = fixture.CreateContext())
        {
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = anonId, MailingListId = listId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == listId));
    }

    // The duplicate membership's delete trigger writes a "Removed" event. It runs in the merge's
    // save, so the events must be re-pointed after that save, or the new event names a subscriber
    // that no longer exists.
    [Fact]
    public async Task Merge_LeavesNoSubscriptionEventOnTheAbsorbedRowsId()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var listId = await JoinListAsync(mineId);
        await using (var seed = fixture.CreateContext())
        {
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = anonId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriptionEvents.AnyAsync(e => e.SubscriberId == anonId));
        Assert.True(await verify.SubscriptionEvents.AnyAsync(
            e => e.SubscriberId == mineId && e.MailingListId == listId && e.Kind == "Removed"));
    }

    // Two rows of one person on the same summary: the changes gathered on the row that goes are
    // not lost with it. They move to the row that stays while it waits, or are set free for the
    // next summary once it has gone.
    [Theory]
    [InlineData("Pending", true)]
    [InlineData("Sent", false)]
    public async Task Merge_CollidingSummaryRows_KeepTheDroppedRowsGatheredChanges(
        string survivorsStatus, bool movedToTheSurvivor)
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var pageId = await FollowPageAsync(anonId);
        var digestSendId = await SeedSendAsync();
        var mineRow = await SendRecipientWithStatusAsync(digestSendId, mineId, survivorsStatus);
        var anonRow = await SendRecipientWithStatusAsync(digestSendId, anonId, "Pending");
        var changeSendId = Guid.NewGuid();
        _sendIds.Add(changeSendId);
        var itemId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = changeSendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "Held", CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            var follow = await seed.PageSubscriptions.SingleAsync(s => s.SubscriberId == anonId && s.PageNodeId == pageId);
            seed.NotificationDigestItems.Add(new NotificationDigestItem
            {
                Id = itemId, NotificationSendId = changeSendId, PageSubscriptionId = follow.Id,
                DigestRecipientId = anonRow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r => r.Id == anonRow));
        var item = await verify.NotificationDigestItems.SingleAsync(i => i.Id == itemId);
        Assert.Equal(movedToTheSurvivor ? mineRow : null, item.DigestRecipientId);
    }

    // A summary that already went out (or may have) has delivered the changes on its row. Setting
    // them free would put them in the next summary a second time, so they go with the row.
    [Theory]
    [InlineData("Sent")]
    [InlineData("Sending")]
    public async Task Merge_DroppedSummaryRowThatWentOut_DoesNotFreeItsChangesForASecondSummary(string droppedStatus)
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var pageId = await FollowPageAsync(anonId);
        var digestSendId = await SeedSendAsync();
        // A Sending survivor wins the tie, so the absorbed row is the dropped one only when both match.
        await SendRecipientWithStatusAsync(digestSendId, mineId, droppedStatus);
        var anonRow = await SendRecipientWithStatusAsync(digestSendId, anonId, droppedStatus);
        var itemId = await SeedGatheredItemAsync(anonId, pageId, anonRow);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r => r.Id == anonRow));
        Assert.False(await verify.NotificationDigestItems.AnyAsync(i => i.Id == itemId && i.DigestRecipientId == null));
    }

    // Two Pending rows on one summary: the survivor's copy may hold the address the person has
    // just left, which the sender would skip as AddressChanged. The copy for the new address stays.
    [Fact]
    public async Task Merge_TwoPendingSummaryRows_KeepsTheOneGatheredForTheNewAddress()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var digestSendId = await SeedSendAsync();
        var mineRow = await SendRecipientWithStatusAsync(
            digestSendId, mineId, "Pending", sentToEmail: "old-address@example.test");
        var anonRow = await SendRecipientWithStatusAsync(
            digestSendId, anonId, "Pending", sentToEmail: _email);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r => r.Id == mineRow));
        var kept = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == anonRow);
        Assert.Equal(mineId, kept.SubscriberId);
        Assert.Equal(_email, kept.SentToEmail);
    }

    private async Task<Guid> SeedGatheredItemAsync(Guid followerId, Guid pageId, Guid digestRecipientId)
    {
        var changeSendId = Guid.NewGuid();
        _sendIds.Add(changeSendId);
        var itemId = Guid.NewGuid();
        await using var seed = fixture.CreateContext();
        seed.NotificationSends.Add(new NotificationSend
        {
            Id = changeSendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "Held", CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        var follow = await seed.PageSubscriptions.SingleAsync(s => s.SubscriberId == followerId && s.PageNodeId == pageId);
        seed.NotificationDigestItems.Add(new NotificationDigestItem
        {
            Id = itemId, NotificationSendId = changeSendId, PageSubscriptionId = follow.Id,
            DigestRecipientId = digestRecipientId, CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        return itemId;
    }

    [Fact]
    public async Task MergingRePointsSendHistoryInsteadOfDeletingIt()
    {
        // A merge is one person becoming one row, not that row's mailing history disappearing.
        // Deleting the absorbed row's recipient rows along with it would shrink "Emails sent" and
        // the delivery mix on the stats dashboard retroactively, for a send that genuinely went out.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        var recipientId = await SendRecipientAsync(sendId, anonId);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.Equal(mineId, row.SubscriberId);
    }

    [Fact]
    public async Task MergingDropsADuplicateSendRecipientRatherThanViolatingTheUniqueIndex()
    {
        // Both rows already have a recipient row on the same send — the collision a naive re-point
        // would crash on, the same shape as the list-membership and page-follow cases above.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        await SendRecipientAsync(sendId, mineId);
        await SendRecipientAsync(sendId, anonId);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(mineId, row.SubscriberId);
    }

    [Fact]
    public async Task Reconcile_CollisionWithADuplicateAddressSkip_KeepsTheRealSentRecordInstead()
    {
        // A confirmed anonymous row and a signed-in row on one address can both follow a page, so
        // one of them is skipped as a duplicate address. The collision rule must not delete history:
        // a duplicate-address placeholder carries no delivery evidence at all, so it must never win
        // over a row that genuinely records an email having gone out.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        await SendRecipientWithStatusAsync(sendId, mineId, "Skipped", skipReason: "DuplicateAddress");
        var realSentId = await SendRecipientWithStatusAsync(sendId, anonId, "Sent");

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(realSentId, row.Id);
        Assert.Equal(mineId, row.SubscriberId);
        Assert.Equal("Sent", row.Status);
    }

    [Fact]
    public async Task Reconcile_CollisionWithADuplicateAddressSkip_KeepsAPendingRowRatherThanLosingTheSend()
    {
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        await SendRecipientWithStatusAsync(sendId, mineId, "Skipped", skipReason: "DuplicateAddress");
        var pendingId = await SendRecipientWithStatusAsync(sendId, anonId, "Pending");

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(pendingId, row.Id);
        Assert.Equal(mineId, row.SubscriberId);
        Assert.Equal("Pending", row.Status);
    }

    [Fact]
    public async Task Reconcile_CollisionWhereTheSurvivorsRowIsSendingOrSent_BeatsAnAbsorbedFailedRow()
    {
        // Sending is ranked with Sent: a row a worker is still handing to Notify may already have
        // gone out, so it must not lose a collision to an absorbed row that has already settled as
        // Failed, even though "settled" would otherwise beat "in progress".
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        var sendingId = await SendRecipientWithStatusAsync(sendId, mineId, "Sending");
        await SendRecipientWithStatusAsync(sendId, anonId, "Failed");

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(sendingId, row.Id);
        Assert.Equal(mineId, row.SubscriberId);
        Assert.Equal("Sending", row.Status);
    }

    [Fact]
    public async Task Reconcile_CollisionTieBetweenSendingAndSent_KeepsTheSendingRow()
    {
        // Sending and Sent tie on rank. A worker mid-way through handing a row to Notify is the one
        // still going to write to it, so a genuine tie between the two is broken towards Sending
        // regardless of which side — the survivor's own row or the absorbed one — holds it.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        await SendRecipientWithStatusAsync(sendId, mineId, "Sent");
        var sendingId = await SendRecipientWithStatusAsync(sendId, anonId, "Sending");

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(sendingId, row.Id);
        Assert.Equal(mineId, row.SubscriberId);
        Assert.Equal("Sending", row.Status);
    }

    [Fact]
    public async Task Reconcile_LocksRecipientRowsBeforeSubscriberRows_AgainstAGenuinelyBlockedRecipientRow()
    {
        // Forces the fixed lock order directly, rather than trusting two tasks to interleave: a raw
        // connection holds the survivor's recipient row, so the merge can only be part-way through
        // (blocked on that row) when a third connection checks whether the subscriber rows are
        // still free. On the old code, which locked subscriber rows first, that NOWAIT select would
        // fail immediately instead of succeeding.
        //
        // The rank shape also matters: the absorbed row is Failed (rank 3), the survivor's own row
        // is left Pending (rank 1), so the merge must delete the survivor's row and keep the
        // absorbed one — the collision this class exists to get right, not a case where nothing
        // needs deleting.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        var survivorRecipientId = await SendRecipientWithStatusAsync(sendId, mineId, "Pending");
        var absorbedRecipientId = await SendRecipientWithStatusAsync(sendId, anonId, "Failed");

        await using var holdConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holdConnection.OpenAsync();
        await using var holdTx = await holdConnection.BeginTransactionAsync();
        await using (var holdCommand = new Npgsql.NpgsqlCommand(
            "SELECT id FROM notification_send_recipients WHERE id = @id FOR UPDATE", holdConnection, holdTx))
        {
            holdCommand.Parameters.AddWithValue("id", survivorRecipientId);
            await using var reader = await holdCommand.ExecuteReaderAsync();
        }

        await using var ctx = fixture.CreateContext();
        var mergeTask = Sut(ctx).ReconcileAsync(Identity());

        try
        {
            await WaitUntilWaitingOnAsync("notification_send_recipients", expectedWaiters: 1);

            // Red on the old lock order: with subscriber rows taken first, this NOWAIT select would
            // itself hit a lock and throw, rather than returning cleanly while the merge still waits
            // on the recipient row above.
            await using var probeConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await probeConnection.OpenAsync();
            await using var probeCommand = new Npgsql.NpgsqlCommand(
                "SELECT id FROM subscribers WHERE user_sub = @sub OR email_normalised = @email FOR UPDATE NOWAIT",
                probeConnection);
            probeCommand.Parameters.AddWithValue("sub", _sub);
            probeCommand.Parameters.AddWithValue("email", _email);
            await using var probeReader = await probeCommand.ExecuteReaderAsync();
            var probedIds = new List<Guid>();
            while (await probeReader.ReadAsync()) probedIds.Add(probeReader.GetGuid(0));
            Assert.Equal(2, probedIds.Count);
        }
        finally
        {
            await holdTx.CommitAsync();
        }

        var outcome = await mergeTask;

        Assert.Equal(ReconcileOutcome.Merged, outcome);
        await using var verify = fixture.CreateContext();
        var recipients = await verify.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).ToListAsync();
        var survivor = Assert.Single(recipients);
        Assert.Equal(absorbedRecipientId, survivor.Id);
        Assert.Equal(mineId, survivor.SubscriberId);
        Assert.Equal("Failed", survivor.Status);
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r => r.Id == survivorRecipientId));
    }

    [Fact]
    public async Task Reconcile_CollisionWhereTheAbsorbedRowIsGenuinelySkipped_BeatsASurvivorsPendingRow()
    {
        // A genuine Skipped (a send-wide or address-wide refusal — suppressed, cancelled, no
        // template) is settled evidence that nothing was sent, same as a Failed attempt, and so
        // outranks a row that is still waiting to be picked up.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        await SendRecipientWithStatusAsync(sendId, mineId, "Pending");
        var skippedId = await SendRecipientWithStatusAsync(sendId, anonId, "Skipped", skipReason: "Suppressed");

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(skippedId, row.Id);
        Assert.Equal(mineId, row.SubscriberId);
        Assert.Equal("Skipped", row.Status);
    }

    [Fact]
    public async Task Reconcile_ConcurrentlyWithADeliveryStatusApply_BothLandCorrectly()
    {
        // A genuine cross-service race: the merge and the delivery-status reconciler's ApplyAsync
        // (by way of SuppressAddressAsync) both lock recipient rows and then subscriber rows on the
        // same address. Run concurrently for real — the deterministic lock-order proof above is the
        // one that would catch a regression reliably; this is the end-to-end shape on top of it.
        var mineId = await SignedInAsync();
        var anonId = await AnonymousAsync();
        var sendId = await SeedSendAsync();
        var messageId = Guid.NewGuid().ToString();
        var mineRecipientId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = mineRecipientId, NotificationSendId = sendId, SubscriberId = mineId,
                Status = "Sent", CreatedAtUtc = DateTime.UtcNow, SentAtUtc = DateTime.UtcNow,
                NotifyMessageId = messageId, Attempts = 1, SentToEmail = _email
            });
            await seed.SaveChangesAsync();
        }
        await SendRecipientWithStatusAsync(sendId, anonId, "Failed");

        var statusClient = Substitute.For<INotifyDeliveryStatusClient>();
        statusClient.GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage(
                [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, DateTime.UtcNow)],
                false));
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserId.Returns("rules-engine-worker");

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();

        var reconcileTask = Sut(ctx1).ReconcileAsync(Identity());
        var applyTask = new DeliveryStatusReconciler(
                ctx2, statusClient, currentUser, NullLogger<DeliveryStatusReconciler>.Instance)
            .ReconcileDueAsync(DateTime.UtcNow);

        await Task.WhenAll(reconcileTask, applyTask);

        await using var verify = fixture.CreateContext();
        var recipients = await verify.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).ToListAsync();
        var survivor = Assert.Single(recipients);
        Assert.Equal(mineRecipientId, survivor.Id);
        Assert.Equal(mineId, survivor.SubscriberId);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, survivor.DeliveryStatus);

        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == mineId);
        Assert.NotNull(subscriber.SuppressedAtUtc);
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonId));
    }

    [Fact]
    public async Task Reconcile_NeverLocksTheSurvivorsOwnRecipientRow_OnlyRowsAMergeCouldActuallyAbsorb()
    {
        // The survivor's own recipient rows are locked only when there is an anonymous row on the
        // address for them to actually collide with (see the lock query in ReconcileAsync). With
        // nothing to absorb, a sign-in must not wait behind an unrelated transaction that happens
        // to hold one of those rows — otherwise every sign-in by someone with send history pays the
        // cost of locking rows a merge can never touch.
        var mineId = await SignedInAsync();
        var sendId = await SeedSendAsync();
        var recipientId = await SendRecipientAsync(sendId, mineId);

        await using var holder = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holder.OpenAsync();
        await using var holderTx = await holder.BeginTransactionAsync();
        await using (var lockCmd = holder.CreateCommand())
        {
            lockCmd.CommandText = "SELECT id FROM notification_send_recipients WHERE id = @id FOR UPDATE";
            lockCmd.Parameters.AddWithValue("id", recipientId);
            await lockCmd.ExecuteNonQueryAsync();
        }

        try
        {
            await using var ctx = fixture.CreateContext();
            // No anonymous row on the address: nothing to absorb, so this should complete
            // immediately. If the reconciler still locked the survivor's own row above, it would
            // block behind holderTx until it times out or the holder releases.
            var reconcile = Sut(ctx).ReconcileAsync(Identity());
            var completed = await Task.WhenAny(reconcile, Task.Delay(TimeSpan.FromSeconds(10)));

            Assert.Same(reconcile, completed);
            Assert.Equal(ReconcileOutcome.Refreshed, await reconcile);
        }
        finally
        {
            await holderTx.RollbackAsync();
        }
    }

    [Fact]
    public async Task MergingKeepsSuppressionFromEitherSide()
    {
        // Someone whose address hard-bounced must not become mailable again by signing in.
        await SignedInAsync();
        await AnonymousAsync(suppressed: true);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity());

        var survivor = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == _email);
        Assert.NotNull(survivor.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.PermanentFailure, survivor.SuppressionReason);
    }

    [Fact]
    public async Task Merge_KeepsTheLaterSuppressionClearedAt()
    {
        var signedInId = await SignedInAsync(suppressionClearedAtUtc: DateTime.UtcNow.AddDays(-5));
        var anonymousId = await AnonymousAsync(suppressionClearedAtUtc: DateTime.UtcNow.AddDays(-1));

        // Read back what was actually stored (Postgres rounds to microseconds) rather than compare
        // against the in-memory value written above.
        DateTime expectedLater;
        await using (var check = fixture.CreateContext())
        {
            expectedLater = (await check.Subscribers.SingleAsync(s => s.Id == anonymousId)).SuppressionClearedAtUtc!.Value;
            _ = signedInId;
        }

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).ReconcileAsync(Identity());

        var survivor = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == _email);
        Assert.Equal(expectedLater, survivor.SuppressionClearedAtUtc);
    }

    // ── Case 4 — two accounts are two accounts ──────────────────────────────

    [Fact]
    public async Task TwoSignedInRowsSharingAnAddress_AreLeftAlone()
    {
        // Merging would silently move somebody's subscriptions onto an account that is not theirs.
        // Tolerated rather than prevented, because a global unique index on the address would turn
        // this identity-provider quirk into a failed sign-in.
        var otherSub = $"dsi-other-{Guid.NewGuid():N}";
        await SignedInAsync(otherSub);
        await SignedInAsync();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).ReconcileAsync(Identity());

        Assert.Equal(ReconcileOutcome.AmbiguousLeftAlone, outcome);
        Assert.Equal(2, await ctx.Subscribers.CountAsync(s => s.EmailNormalised == _email));
    }

    [Fact]
    public async Task TwoSignedInRowsSharingAnAddress_LogOneWarning_NamingTheRowAndNotTheAddress()
    {
        var otherSub = $"dsi-other-{Guid.NewGuid():N}";
        await SignedInAsync(otherSub);
        var mineId = await SignedInAsync();
        var logger = new WarningLogger();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx, logger).ReconcileAsync(Identity());

        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("share one address", warning);
        Assert.Contains(mineId.ToString(), warning);
        Assert.DoesNotContain(_email, warning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_sub, warning);
    }

    [Fact]
    public async Task OneSignedInRowPerAddress_LogsNoWarning()
    {
        await AnonymousAsync();
        var logger = new WarningLogger();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx, logger).ReconcileAsync(Identity());

        Assert.Empty(logger.Warnings);
    }

    private sealed class WarningLogger : ILogger<SubscriberReconciler>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    // ── Two sign-ins at once ────────────────────────────────────────────────

    [Fact]
    public async Task TwoParallelSignIns_ForTheSameMerge_MergeOnce_AndDoNotDeadlock()
    {
        // The same person signs in on two devices at the same moment. Both reconciles find the same
        // anonymous row to fold in. Rows are locked in one order inside one transaction, so one
        // waits for the other: one reports the merge, the other finds nothing left to fold in.
        var anonId = await AnonymousAsync();
        var mineId = await SignedInAsync();
        var listId = await JoinListAsync(anonId);

        async Task<ReconcileOutcome> SignInAsync()
        {
            await using var ctx = fixture.CreateContext();
            return await Sut(ctx).ReconcileAsync(Identity());
        }

        var outcomes = await Task.WhenAll(SignInAsync(), SignInAsync())
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(1, outcomes.Count(o => o == ReconcileOutcome.Merged));
        Assert.Equal(1, outcomes.Count(o => o == ReconcileOutcome.Refreshed));
        await using var verify = fixture.CreateContext();
        var only = Assert.Single(await verify.Subscribers.Where(s => s.EmailNormalised == _email).ToListAsync());
        Assert.Equal(mineId, only.Id);
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonId));
        Assert.Equal(1, await verify.ListSubscriptions
            .CountAsync(s => s.SubscriberId == mineId && s.MailingListId == listId));
    }

    // ── Idempotence ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ReconcilingTwice_ChangesNothingTheSecondTime()
    {
        await AnonymousAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        Assert.Equal(ReconcileOutcome.Claimed, await sut.ReconcileAsync(Identity()));
        Assert.Equal(ReconcileOutcome.Refreshed, await sut.ReconcileAsync(Identity()));
        Assert.Single(await ctx.Subscribers.Where(s => s.EmailNormalised == _email).ToListAsync());
    }

    [Fact]
    public async Task ReconcilingRefreshesTheOrganisationSnapshot()
    {
        // The snapshot is what a mailing-list export segments on, so somebody who changed school
        // must not stay filed under the old one.
        var id = await SignedInAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).ReconcileAsync(Identity() with { OrganisationName = "New School", Ukprn = "99999999" });

        var row = await ctx.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal("New School", row.OrganisationName);
        Assert.Equal("99999999", row.Ukprn);
    }

    [Fact]
    public async Task SignIn_OverwritesTheWholeOrganisationSnapshotTogether()
    {
        var id = await SignedInAsync();
        await using (var seed = fixture.CreateContext())
        {
            var row = await seed.Subscribers.SingleAsync(s => s.Id == id);
            row.OrganisationName = "Old School";
            row.OrganisationUrn = "100000";
            row.OrganisationLaestab = "9331111";
            row.OrganisationTypeId = "11";
            row.Ukprn = "10009999";
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        // The organisation is one fact about the subscriber, not several independent ones: a later
        // sign-in with a full new snapshot replaces every field of it together.
        await Sut(ctx).ReconcileAsync(Identity() with
        {
            OrganisationName = "New School", OrganisationUrn = "200000",
            OrganisationLaestab = "9339999", OrganisationTypeId = "28", Ukprn = "20009999"
        });

        var row2 = await ctx.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Equal("New School", row2.OrganisationName);
        Assert.Equal("200000", row2.OrganisationUrn);
        Assert.Equal("9339999", row2.OrganisationLaestab);
        Assert.Equal("28", row2.OrganisationTypeId);
        Assert.Equal("20009999", row2.Ukprn);
    }

    [Fact]
    public async Task SignIn_WithNoOrganisationUrnLaestabOrTypeClaim_ClearsTheOldValues()
    {
        // The case this exists for: someone moves from a school to a trust with no URN, LAESTAB or
        // type. The row must not stay filed under the old school's segments once it carries the
        // trust's name — an admin filtering by local authority, or an export, would otherwise still
        // count them as a School A contact.
        var id = await SignedInAsync();
        await using (var seed = fixture.CreateContext())
        {
            var row = await seed.Subscribers.SingleAsync(s => s.Id == id);
            row.OrganisationUrn = "100000";
            row.OrganisationLaestab = "9331111";
            row.OrganisationTypeId = "11";
            row.Ukprn = "10001234";
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        // Claims enrichment emits organisation_urn and organisation_laestab as empty strings for an
        // organisation with neither, and leaves organisation_type_id and ukprn off the identity
        // entirely, so both forms of "the org has none" are exercised here. UKPRN is one of the
        // organisation's own claims, not a fact independent of it — a move to an organisation with
        // no UKPRN must clear a stale one from a previous organisation, exactly like the other three.
        await Sut(ctx).ReconcileAsync(Identity() with
        {
            OrganisationName = string.Empty, OrganisationUrn = string.Empty,
            OrganisationLaestab = null, OrganisationTypeId = null, Ukprn = null
        });

        var row2 = await ctx.Subscribers.SingleAsync(s => s.Id == id);
        Assert.Null(row2.OrganisationName);
        Assert.Null(row2.OrganisationUrn);
        Assert.Null(row2.OrganisationLaestab);
        Assert.Null(row2.OrganisationTypeId);
        Assert.Null(row2.Ukprn);
    }

    // Polls pg_stat_activity for at least the given number of backends genuinely blocked waiting
    // for a lock whose query text names the given table, rather than trusting a fixed delay to mean
    // a task has reached that point. Bounded so a real regression fails the test instead of hanging
    // it.
    private async Task WaitUntilWaitingOnAsync(string table, int expectedWaiters)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                $"SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%{table}%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting >= expectedWaiters) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"Timed out waiting for {expectedWaiters} backend(s) blocked on {table}");
    }
}
