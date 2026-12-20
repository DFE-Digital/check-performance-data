using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The list welcome records the subject the email really has, greets only the person who joined,
/// does not repeat for a join and leave loop, and says so when it cannot be queued at all.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class ListWelcomeSafeguardTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _listId = Guid.NewGuid();
    private readonly string _listKey = $"lws-{Guid.NewGuid():N}"[..16];
    private readonly Guid _templateId = Guid.NewGuid();
    private readonly string _templateKey = $"lws-tpl-{Guid.NewGuid():N}"[..20];
    private readonly List<string> _addresses = [];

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
            _templateId, "Joined {{ListName}}, {{FirstName|friend}}",
            "Hello {{FirstName|there}}. [Leave]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");

        var result = await Rules(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = $"Welcome {_listKey}", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = _listKey, EmailTemplateKey = _templateKey, IsEnabled = true
        }, "admin");
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Value)));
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

    private SubscriberIdentity NewIdentity(string? address = null)
    {
        address ??= $"welcome-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return new SubscriberIdentity
        {
            UserSub = $"dsi-{Guid.NewGuid():N}", Email = address, FirstName = "Sam", LastName = "Taylor"
        };
    }

    private async Task JoinAsync(SubscriberIdentity identity)
    {
        await using var ctx = fixture.CreateContext();
        await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx)).JoinListAsync(identity, _listKey);
    }

    private async Task LeaveAsync(SubscriberIdentity identity)
    {
        await using var ctx = fixture.CreateContext();
        await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx)).LeaveListAsync(identity.UserSub, _listKey);
    }

    private async Task<List<NotificationSendRecipient>> WelcomeRowsAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSendRecipients
            .Include(r => r.NotificationSend)
            .Where(r => r.NotificationSend.MailingListId == _listId)
            .OrderBy(r => r.CreatedAtUtc)
            .ToListAsync();
    }

    [Fact]
    public async Task Welcome_RecordsTheSubjectOfTheTemplate_WithoutThePersonsName()
    {
        await JoinAsync(NewIdentity());

        var row = Assert.Single(await WelcomeRowsAsync());
        // The list name is the real one. The name uses the author's fallback: the send history is
        // not a place for a person's name.
        Assert.Equal("Joined KS4 updates, friend", row.NotificationSend.Subject);
    }

    [Fact]
    public async Task JoinLeaveJoin_WithinADay_RecordsTheSecondWelcomeAsSkipped()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        await LeaveAsync(identity);

        await JoinAsync(identity);

        var rows = await WelcomeRowsAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Pending", rows[0].Status);
        Assert.Equal("Skipped", rows[1].Status);
        Assert.Equal(NotificationRecipientStates.RecentWelcome, rows[1].SkipReason);
        Assert.Equal(0, rows[1].NotificationSend.RecipientCount);
        Assert.NotNull(rows[1].NotificationSend.CompletedAtUtc);
        Assert.Equal(
            "The person had a welcome to this list in the last 24 hours",
            NotificationSendDisplay.SkipReasonText(rows[1].SkipReason));
    }

    [Fact]
    public async Task ALoop_StaysSkipped_AndNeverQueuesASecondEmail()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        for (var i = 0; i < 3; i++)
        {
            await LeaveAsync(identity);
            await JoinAsync(identity);
        }

        var rows = await WelcomeRowsAsync();
        Assert.Equal(4, rows.Count);
        Assert.Single(rows, r => r.Status == "Pending");
    }

    [Fact]
    public async Task AWelcomeSkippedForAnotherReason_StillCountsAsRecent()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        await using (var ctx = fixture.CreateContext())
        {
            // The person left before the first welcome went, so the drain skipped it.
            await ctx.NotificationSendRecipients
                .Where(r => r.NotificationSend.MailingListId == _listId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Skipped").SetProperty(r => r.SkipReason, "Unsubscribed"));
        }
        await LeaveAsync(identity);

        await JoinAsync(identity);

        var rows = await WelcomeRowsAsync();
        Assert.Equal(NotificationRecipientStates.RecentWelcome, rows[^1].SkipReason);
    }

    [Fact]
    public async Task ARejoinAfterADay_GetsANewWelcome()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients
                .Where(r => r.NotificationSend.MailingListId == _listId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.CreatedAtUtc, DateTime.UtcNow.AddHours(-25))
                    .SetProperty(r => r.Status, "Sent")
                    .SetProperty(r => r.SentAtUtc, DateTime.UtcNow.AddHours(-25)));
        }
        await LeaveAsync(identity);

        await JoinAsync(identity);

        var rows = await WelcomeRowsAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Sent", rows[0].Status);
        Assert.Equal("Pending", rows[1].Status);
    }

    [Fact]
    public async Task AWelcomeToAnotherAccountOnTheMailbox_DoesNotBlockThisAccount()
    {
        var address = $"shared-{Guid.NewGuid():N}@example.test";
        await JoinAsync(NewIdentity(address));

        await JoinAsync(NewIdentity(address));

        var rows = await WelcomeRowsAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Pending", r.Status));
    }

    [Fact]
    public async Task Details_UseOnlyTheJoiningSubscribersOwnName()
    {
        var address = $"shared-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        var other = Guid.NewGuid();
        var joining = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            foreach (var id in new[] { other, joining })
            {
                seed.Subscribers.Add(new Subscriber
                {
                    Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = address, Origin = "SignedIn",
                    ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
                });
            }
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = other, MailingListId = _listId, CreatedAtUtc = DateTime.UtcNow,
                FirstName = "Alex", LastName = "Other"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await SetNamesAsync(ctx, NameCollection.Optional);
        var details = await new ListWelcomeDetailsReader(ctx).GetAsync(_listId, joining);

        Assert.NotNull(details);
        Assert.Equal("KS4 updates", details!.ListName);
        Assert.Null(details.FirstName);
        Assert.Null(details.LastName);
        var own = await new ListWelcomeDetailsReader(ctx).GetAsync(_listId, other);
        Assert.Equal("Alex", own!.FirstName);
        Assert.Equal("Other", own.LastName);
    }

    // A welcome can wait in the outbox while sending is off. If the list stops asking for names in
    // that time, the email is composed without the names, as the list screens show none.
    [Fact]
    public async Task Details_OfAListThatNoLongerCollectsNames_CarryNoNames()
    {
        var subscriber = Guid.NewGuid();
        var address = $"held-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = subscriber, EmailNormalised = address, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            seed.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriber, MailingListId = _listId, CreatedAtUtc = DateTime.UtcNow,
                FirstName = "Sam", LastName = "Held"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await SetNamesAsync(ctx, NameCollection.Optional);
        var whileAsked = await new ListWelcomeDetailsReader(ctx).GetAsync(_listId, subscriber);
        await SetNamesAsync(ctx, NameCollection.None);
        var afterwards = await new ListWelcomeDetailsReader(ctx).GetAsync(_listId, subscriber);

        Assert.Equal("Sam", whileAsked!.FirstName);
        Assert.Equal("KS4 updates", afterwards!.ListName);
        Assert.Null(afterwards.FirstName);
        Assert.Null(afterwards.LastName);
    }

    private async Task SetNamesAsync(PortalDbContext ctx, NameCollection names)
    {
        var list = await ctx.MailingLists.SingleAsync(l => l.Id == _listId);
        list.NameCollection = names;
        await ctx.SaveChangesAsync();
    }

    // A clock that always gives the same instant.
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Welcome_TakesItsTimeFromTheInjectedClock()
    {
        var now = new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.Zero);
        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx), clock: new FixedClock(now)).JoinListAsync(NewIdentity(), _listKey);
        }

        var row = Assert.Single(await WelcomeRowsAsync());
        Assert.Equal(now.UtcDateTime, row.CreatedAtUtc);
        Assert.Equal(now.UtcDateTime, row.NotificationSend.CreatedAtUtc);
    }

    [Fact]
    public async Task JoinLeaveJoin_AfterADayOnTheClock_SendsTheSecondWelcome()
    {
        var identity = NewIdentity();
        await JoinAsync(identity);
        await LeaveAsync(identity);
        // The first welcome went. A welcome that is still waiting to go counts at any age, so it
        // would block the second one however late the rejoin is.
        await using (var sent = fixture.CreateContext())
        {
            await sent.NotificationSendRecipients
                .Where(r => r.NotificationSend.MailingListId == _listId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Sent")
                    .SetProperty(r => r.SentAtUtc, DateTime.UtcNow));
        }

        await using (var ctx = fixture.CreateContext())
        {
            var later = new FixedClock(DateTimeOffset.UtcNow + ListWelcomeSend.RepeatWindow + TimeSpan.FromHours(1));
            await new SubscriptionService(ctx, new FakeSourceCheck(), Rules(ctx), clock: later).JoinListAsync(identity, _listKey);
        }

        var rows = await WelcomeRowsAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Sent", rows[0].Status);
        Assert.Equal("Pending", rows[1].Status);
    }
}
