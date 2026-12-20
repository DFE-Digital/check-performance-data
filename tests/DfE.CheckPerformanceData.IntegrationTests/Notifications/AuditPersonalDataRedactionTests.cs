using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The automatic audit in PortalDbContext.CollectAuditEntries serialises every tracked property of
/// an Added, Modified or Deleted entity into an immutable table. Left unguarded, that would carry
/// an address or a name into a row nothing can ever remove. These tests pin that no personal field
/// reaches audit_entries, on the real write paths that create or change a Subscriber, while an
/// ordinary, non-personal column on a different entity is still audited in full.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class AuditPersonalDataRedactionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task SubscriberInsert_AuditHasNoAddressOrName()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"redact-{listId:N}"[..30];
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        var email = $"redact-{Guid.NewGuid():N}@example.test";
        var identity = new SubscriberIdentity
        {
            UserSub = $"sub-{Guid.NewGuid():N}", Email = email, DisplayName = "Zebedee Quennell"
        };

        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).JoinListAsync(identity, listKey);
        }

        await using var readCtx = fixture.CreateContext();
        var subscriberId = await readCtx.Subscribers.Where(s => s.EmailNormalised == email)
            .Select(s => s.Id).SingleAsync();
        _subscriberIds.Add(subscriberId);

        var entry = await readCtx.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Insert" && a.EntityId == subscriberId.ToString())
            .SingleAsync();

        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain('@', entry.NewValues);
        Assert.DoesNotContain("Zebedee", entry.NewValues);
        Assert.DoesNotContain("Quennell", entry.NewValues);
        Assert.Contains("\"EmailNormalised\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"DisplayName\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"UserSub\":\"[personal data]\"", entry.NewValues);
    }

    [Fact]
    public async Task SubscriberUpdate_ListsTheChangedColumn_ButRedactsItsValue()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"redact-{listId:N}"[..30];
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        var email = $"redact-{Guid.NewGuid():N}@example.test";
        var userSub = $"sub-{Guid.NewGuid():N}";
        var identity = new SubscriberIdentity { UserSub = userSub, Email = email, DisplayName = "Ottoline Vasquez" };

        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).JoinListAsync(identity, listKey);
        }

        Guid id;
        await using (var seedCtx2 = fixture.CreateContext())
        {
            id = await seedCtx2.Subscribers.Where(s => s.UserSub == userSub).Select(s => s.Id).SingleAsync();
        }
        _subscriberIds.Add(id);

        var changed = identity with { DisplayName = "Ottoline Vasquez-Hart" };
        await using (var ctx = fixture.CreateContext())
        {
            // Sign-in refreshes the snapshot row (a later follow or join only notes last-seen),
            // which is the Modified path this test pins.
            await new SubscriberReconciler(ctx, NullLogger<SubscriberReconciler>.Instance).ReconcileAsync(changed);
        }

        await using var readCtx = fixture.CreateContext();
        var entry = await readCtx.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Update" && a.EntityId == id.ToString())
            .OrderByDescending(a => a.Id)
            .FirstAsync();

        Assert.Contains("DisplayName", entry.ChangedColumns);
        Assert.DoesNotContain("Ottoline", entry.OldValues);
        Assert.DoesNotContain("Ottoline", entry.NewValues);
        Assert.Contains("[personal data]", entry.NewValues);
    }

    [Fact]
    public async Task SubscriberInsert_AuditHasNoOrganisationSnapshot()
    {
        // The school a person works at, stored against their row id, can identify them as surely as
        // a name in a small setting, and the audit table cannot have rows removed.
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"redact-{listId:N}"[..30];
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        var userSub = $"sub-{Guid.NewGuid():N}";
        var identity = new SubscriberIdentity
        {
            UserSub = userSub, Email = $"redact-{Guid.NewGuid():N}@example.test", DisplayName = "Head Teacher",
            OrganisationName = "Quennell Hollow Primary", Ukprn = "10098765",
            OrganisationUrn = "123456", OrganisationLaestab = "9876543"
        };

        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).JoinListAsync(identity, listKey);
        }

        await using var readCtx = fixture.CreateContext();
        var subscriberId = await readCtx.Subscribers.Where(s => s.UserSub == userSub)
            .Select(s => s.Id).SingleAsync();
        _subscriberIds.Add(subscriberId);

        var entry = await readCtx.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Insert" && a.EntityId == subscriberId.ToString())
            .SingleAsync();

        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain("Quennell Hollow", entry.NewValues);
        Assert.DoesNotContain("10098765", entry.NewValues);
        Assert.DoesNotContain("123456", entry.NewValues);
        Assert.DoesNotContain("9876543", entry.NewValues);
        Assert.Contains("\"OrganisationName\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"Ukprn\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"OrganisationUrn\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"OrganisationLaestab\":\"[personal data]\"", entry.NewValues);
    }

    [Fact]
    public async Task AnonymousSignupInsert_AuditHasNoAddress()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"redact-{listId:N}"[..30];
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);

        var address = $"redact-{Guid.NewGuid():N}@example.test";
        await using (var ctx = fixture.CreateContext())
        {
            var sut = new OpenSignupService(
                ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(mailer), TestRateLimiter.For(ctx), new FakeSourceCheck(),
                Options.Create(new NotificationAbuseSettings()), NullLogger<OpenSignupService>.Instance, NoRules.Service());
            await sut.RequestAsync(address, listKey, "client-redact");
        }

        await using var readCtx = fixture.CreateContext();
        var subscriberId = await readCtx.Subscribers.Where(s => s.EmailNormalised == address)
            .Select(s => s.Id).SingleAsync();
        _subscriberIds.Add(subscriberId);

        var entry = await readCtx.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Insert" && a.EntityId == subscriberId.ToString())
            .SingleAsync();

        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain('@', entry.NewValues);
        Assert.Contains("\"EmailNormalised\":\"[personal data]\"", entry.NewValues);
    }

    [Fact]
    public async Task ListSubscriptionNames_AreRedactedInTheAudit()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);

        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"redact-{listId:N}"[..30], Name = "KS4 updates", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, EmailNormalised = $"{subscriberId:N}@example.test", Origin = "Anonymous",
            CreatedAtUtc = DateTime.UtcNow
        });
        var membershipId = Guid.NewGuid();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = membershipId, SubscriberId = subscriberId, MailingListId = listId,
            CreatedAtUtc = DateTime.UtcNow, FirstName = "Zebedee", LastName = "Quennell"
        });
        await ctx.SaveChangesAsync();

        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "ListSubscription" && a.Action == "Insert" && a.EntityId == membershipId.ToString())
            .SingleAsync();

        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain("Zebedee", entry.NewValues);
        Assert.DoesNotContain("Quennell", entry.NewValues);
        Assert.Contains("\"FirstName\":\"[personal data]\"", entry.NewValues);
        Assert.Contains("\"LastName\":\"[personal data]\"", entry.NewValues);
    }

    [Fact]
    public async Task NonPersonalColumns_AreStillAuditedInFull()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var listKey = $"redact-{listId:N}"[..30];
        var originalName = $"Original name {listId:N}"[..40];
        var newName = $"Renamed {listId:N}"[..40];

        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = listKey, Name = originalName, IsActive = true, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            await new MailingListAdminService(ctx).UpdateAsync(listId, newName, null, "admin-sub");
        }

        await using var readCtx = fixture.CreateContext();
        var entry = await readCtx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.Action == "Update" && a.EntityId == listId.ToString())
            .OrderByDescending(a => a.Id)
            .FirstAsync();

        Assert.Contains(newName, entry.NewValues);
    }
}
