using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The list welcome is queued in the same save as the membership it welcomes. A person's own new
/// membership queues one; nothing else does.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class ListWelcomeTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _listId = Guid.NewGuid();
    private readonly string _listKey = $"lw-{Guid.NewGuid():N}"[..16];
    private readonly Guid _templateId = Guid.NewGuid();
    private readonly string _templateKey = $"lw-tpl-{Guid.NewGuid():N}"[..20];
    private readonly List<string> _addresses = [];
    private Guid? _ruleId;

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = _templateKey, Name = $"Welcome {_templateKey}",
            Trigger = EmailTemplateTriggers.ListJoined,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var templates = new EmailTemplateService(
            ctx, notifySettings: null, new SteppableTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-1)));
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(
            _templateId, "Joined {{ListName}}", "Hello {{FirstName|there}}. [Leave]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.MailingListId == _listId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        var ids = await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.NotificationRules.Where(r => r.EmailTemplateKey == _templateKey).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
    }

    private static NotificationRuleService Rules(PortalDbContext ctx) => new(ctx, new EmailTemplateService(ctx));

    private async Task TurnRuleOnAsync()
    {
        await using var ctx = fixture.CreateContext();
        var result = await Rules(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = $"Welcome {_listKey}", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = _listKey, EmailTemplateKey = _templateKey, IsEnabled = true
        }, "admin");
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Value)));
        _ruleId = result.Id;
    }

    private string NewAddress()
    {
        var address = $"welcome-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return address;
    }

    private SubscriberIdentity NewIdentity(string? address = null) => new()
    {
        UserSub = $"dsi-{Guid.NewGuid():N}", Email = address ?? NewAddress(), FirstName = "Sam", LastName = "Taylor"
    };

    private async Task JoinAsync(SubscriberIdentity identity, PortalDbContext? context = null)
    {
        await using var own = context is null ? fixture.CreateContext() : null;
        var ctx = context ?? own!;
        await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx)).JoinListAsync(identity, _listKey);
    }

    private async Task<List<NotificationSend>> SendsAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSends.Where(s => s.MailingListId == _listId).ToListAsync();
    }

    private OpenSignupService OpenSignup(PortalDbContext ctx) => new(
        ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(Substitute.For<INotificationMailer>()),
        TestRateLimiter.For(ctx), new FakeSourceCheck(), Options.Create(new NotificationAbuseSettings()),
        NullLogger<OpenSignupService>.Instance, Rules(ctx));

    // An address that asked to join and has not yet clicked its link, with the link.
    private async Task<string> PendingConfirmLinkAsync(string address)
    {
        await using var ctx = fixture.CreateContext();
        var subscriber = new Subscriber
        {
            Id = Guid.NewGuid(), EmailNormalised = address, Origin = "Anonymous", CreatedAtUtc = DateTime.UtcNow
        };
        ctx.Subscribers.Add(subscriber);
        await ctx.SaveChangesAsync();
        return await ConfirmAddressToken.MintAsync(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), DateTime.UtcNow, TimeSpan.FromDays(7), subscriber.Id, _listId, null,
            SubscriberNames.None, CancellationToken.None);
    }

    private async Task ConfirmAsync(string token)
    {
        await using var ctx = fixture.CreateContext();
        await OpenSignup(ctx).ConfirmAsync(token, null, null);
    }

    // The join resolved the live welcome version before an admin ended it. The version is locked
    // inside the join's transaction, so the change is waited for and seen, and no welcome names a
    // version that was no longer live when the welcome was saved.
    [Fact]
    public async Task SignedInJoin_RacingTheEndOfTheLiveWelcomeVersion_QueuesNoWelcomeForIt()
    {
        await TurnRuleOnAsync();
        await using var end = await UncommittedChange.EndTemplateVersionsAsync(
            fixture.ConnectionString, _templateId, DateTime.UtcNow.AddMinutes(-1));

        await end.CommitWhileRunningAsync(async () =>
        {
            await JoinAsync(NewIdentity());
            return true;
        });

        Assert.Empty(await SendsAsync());
    }

    [Fact]
    public async Task SignedInJoin_WithTheRuleOn_QueuesOneWelcome()
    {
        await TurnRuleOnAsync();
        var identity = NewIdentity();

        await JoinAsync(identity);

        var send = Assert.Single(await SendsAsync());
        Assert.Equal("ListWelcome", send.Kind);
        Assert.Equal(1, send.RecipientCount);
        await using var ctx = fixture.CreateContext();
        var recipient = await ctx.NotificationSendRecipients
            .Include(r => r.Subscriber).SingleAsync(r => r.NotificationSendId == send.Id);
        Assert.Equal("Pending", recipient.Status);
        Assert.Equal(identity.UserSub, recipient.Subscriber!.UserSub);
    }

    [Fact]
    public async Task SignedInJoin_WithTheRuleOff_QueuesNothing()
    {
        await JoinAsync(NewIdentity());

        Assert.Empty(await SendsAsync());
        await using var ctx = fixture.CreateContext();
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == _listId));
    }

    [Fact]
    public async Task SignedInJoin_AlreadyMember_QueuesNothing()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        await TurnRuleOnAsync();

        await JoinAsync(identity);

        Assert.Empty(await SendsAsync());
    }

    [Fact]
    public async Task SignedInJoin_RaceOnTheMembership_QueuesOneWelcome()
    {
        await TurnRuleOnAsync();
        var identity = NewIdentity();
        // The subscriber row must exist first: the other request joins the same person just
        // before this one saves its membership.
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = identity.UserSub, EmailNormalised = identity.Email,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        var race = new RacingJoin(async () => await JoinAsync(identity));
        await using var ctx = fixture.CreateRetryingContext(race);

        await JoinAsync(identity, ctx);

        Assert.True(race.Fired);
        Assert.Single(await SendsAsync());
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.ListSubscriptions.CountAsync(s => s.MailingListId == _listId));
    }

    [Fact]
    public async Task AnonymousConfirm_QueuesOneWelcome()
    {
        await TurnRuleOnAsync();
        var address = NewAddress();
        var token = await PendingConfirmLinkAsync(address);

        await ConfirmAsync(token);

        var send = Assert.Single(await SendsAsync());
        await using var ctx = fixture.CreateContext();
        var recipient = await ctx.NotificationSendRecipients
            .Include(r => r.Subscriber).SingleAsync(r => r.NotificationSendId == send.Id);
        Assert.Equal(address, recipient.Subscriber!.EmailNormalised);
    }

    [Fact]
    public async Task AnonymousConfirm_SecondConfirmOfAUsedLink_QueuesNothingMore()
    {
        await TurnRuleOnAsync();
        var token = await PendingConfirmLinkAsync(NewAddress());

        await ConfirmAsync(token);
        await ConfirmAsync(token);

        Assert.Single(await SendsAsync());
    }

    // A double click fires the same POST twice. Each reads the link as live and the membership as
    // new, and only one insert wins the unique index. The others must queue no second welcome.
    [Fact]
    public async Task AnonymousConfirm_SubmittedAtOnce_QueuesOneWelcome()
    {
        await TurnRuleOnAsync();
        var token = await PendingConfirmLinkAsync(NewAddress());

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ConfirmAsync(token)));

        Assert.Single(await SendsAsync());
    }

    // The same race, checked for what it leaves behind: one membership, whichever confirm lost the
    // unique index. Every request answers "confirmed" with a manage link of its own, because the
    // browser shows the last response of a double click, and that page's link must work. A later
    // email revokes these links (RevokeEarlierPreferencesLinksAsync).
    [Fact]
    public async Task AnonymousConfirm_SubmittedAtOnce_LeavesOneMembership_AndEachAnswerHasALiveManageLink()
    {
        await TurnRuleOnAsync();
        var address = NewAddress();
        var token = await PendingConfirmLinkAsync(address);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var each = fixture.CreateContext();
            return await OpenSignup(each).ConfirmAsync(token, null, null);
        }));

        Assert.All(outcomes, o => Assert.Equal(ConfirmSignupResult.Confirmed, o.Result));
        await using var ctx = fixture.CreateContext();
        var subscriberId = await ctx.Subscribers
            .Where(s => s.EmailNormalised == address).Select(s => s.Id).SingleAsync();
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(
            s => s.SubscriberId == subscriberId && s.MailingListId == _listId));
        foreach (var outcome in outcomes)
        {
            Assert.False(string.IsNullOrEmpty(outcome.ManageToken));
            var preferences = await new TokenPreferencesService(ctx).GetAsync(outcome.ManageToken!);
            Assert.NotNull(preferences);
            Assert.Equal(_listId, Assert.Single(preferences.Lists).Id);
        }
    }

    // A list that collects no names keeps none, even when the sign-in claims carry them.
    [Fact]
    public async Task SignedInJoin_ListCollectsNoNames_StoresNoNamesFromTheSignIn()
    {
        await using (var seed = fixture.CreateContext())
        {
            await seed.MailingLists.Where(l => l.Id == _listId)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.NameCollection, NameCollection.None));
        }
        var identity = NewIdentity();
        Assert.False(string.IsNullOrEmpty(identity.FirstName));
        Assert.False(string.IsNullOrEmpty(identity.LastName));

        await JoinAsync(identity);

        await using var ctx = fixture.CreateContext();
        var membership = await ctx.ListSubscriptions
            .SingleAsync(s => s.MailingListId == _listId && s.Subscriber.UserSub == identity.UserSub);
        Assert.Null(membership.FirstName);
        Assert.Null(membership.LastName);
    }

    [Fact]
    public async Task Join_SuppressedAddress_QueuesNothing()
    {
        await TurnRuleOnAsync();
        var identity = NewIdentity();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = identity.UserSub, EmailNormalised = identity.Email,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "HardBounce"
            });
            await seed.SaveChangesAsync();
        }

        await JoinAsync(identity);

        Assert.Empty(await SendsAsync());
        await using var ctx = fixture.CreateContext();
        Assert.Equal(1, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == _listId));
    }

    [Fact]
    public async Task Join_ListRuleTemplateUnpublished_QueuesNothing()
    {
        await TurnRuleOnAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId)
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.PublishFromUtc, (DateTime?)null));
        }

        await JoinAsync(NewIdentity());

        Assert.Empty(await SendsAsync());
    }

    [Fact]
    public async Task Welcome_SendRecordsTheListAndTheRuleKey()
    {
        await TurnRuleOnAsync();

        await JoinAsync(NewIdentity());

        var send = Assert.Single(await SendsAsync());
        await using var ctx = fixture.CreateContext();
        var rule = await ctx.NotificationRules.SingleAsync(r => r.Id == _ruleId);
        Assert.Equal(rule.Key, send.RuleKey);
        Assert.Equal(_listId, send.MailingListId);
        Assert.Null(send.PageNodeId);
        Assert.NotNull(send.EmailTemplateVersionId);
        Assert.Contains("KS4 updates", send.Subject);
    }

    // A welcome still waiting to go renders the membership at send time. A rejoin after the wait,
    // while it still waits (sending held, say), would otherwise queue a second welcome for the
    // same membership. The waiting one is enough.
    [Fact]
    public async Task Rejoin_WhileTheFirstWelcomeStillWaits_QueuesNoSecondOne()
    {
        await TurnRuleOnAsync();
        var identity = NewIdentity();
        await JoinAsync(identity);
        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx)).LeaveListAsync(identity.UserSub!, _listKey);
            await ctx.NotificationSendRecipients
                .Where(r => r.NotificationSend.MailingListId == _listId)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAtUtc, r => r.CreatedAtUtc.AddHours(-25)));
        }

        await JoinAsync(identity);

        var sends = await SendsAsync();
        Assert.Equal(2, sends.Count);
        Assert.Equal(1, sends.Sum(s => s.RecipientCount));
    }

    // The service sends a welcome by itself. The member who joined did not send it, so neither the
    // send history nor its audit entry names their DfE Sign-in account as the sender.
    [Fact]
    public async Task SignedInJoin_TheWelcomeRecordsNoSender()
    {
        await TurnRuleOnAsync();
        var identity = NewIdentity();

        await JoinAsync(identity);

        var send = Assert.Single(await SendsAsync());
        Assert.Null(send.CreatedBy);
        await using var ctx = fixture.CreateContext();
        var entry = await ctx.AuditEntries
            .SingleAsync(a => a.EntityType == "NotificationSend" && a.EntityId == send.Id.ToString());
        Assert.NotEqual(identity.UserSub, entry.UserId);
    }

    [Fact]
    public async Task Welcome_WritesOneAuditEntry()
    {
        await TurnRuleOnAsync();

        await JoinAsync(NewIdentity());

        var send = Assert.Single(await SendsAsync());
        await using var ctx = fixture.CreateContext();
        var entries = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotificationSend" && a.EntityId == send.Id.ToString()).ToListAsync();
        var entry = Assert.Single(entries);
        Assert.Equal("Queue", entry.Action);
    }

    private sealed class RacingJoin(Func<Task> otherRequest) : SaveChangesInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var adding = eventData.Context?.ChangeTracker.Entries<ListSubscription>()
                .Any(e => e.State == EntityState.Added) == true;
            if (Fired || !adding) return result;
            Fired = true;
            await otherRequest();
            return result;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task AnonymousConfirm_TakesTheWelcomeTimeFromTheInjectedClock()
    {
        await TurnRuleOnAsync();
        var token = await PendingConfirmLinkAsync(NewAddress());
        var now = new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.Zero);

        await using (var ctx = fixture.CreateContext())
        {
            var service = new OpenSignupService(
                ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(Substitute.For<INotificationMailer>()),
                TestRateLimiter.For(ctx), new FakeSourceCheck(), Options.Create(new NotificationAbuseSettings()),
                NullLogger<OpenSignupService>.Instance, Rules(ctx), clock: new FixedClock(now));
            await service.ConfirmAsync(token, null, null);
        }

        var send = Assert.Single(await SendsAsync());
        Assert.Equal(now.UtcDateTime, send.CreatedAtUtc);
    }
}
