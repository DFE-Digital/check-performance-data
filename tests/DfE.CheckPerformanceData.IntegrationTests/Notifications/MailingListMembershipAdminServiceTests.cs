using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// An administrator takes a person off a mailing list. The rows go. The ledger and the audit log
/// say who did it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class MailingListMembershipAdminServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        // audit_entries is append-only at the database level, so those rows stay.
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => e.MailingListId != null && _listIds.Contains(e.MailingListId.Value)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedListAsync()
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"mem-{id:N}"[..30], Name = "Membership test list", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedMemberAsync(params Guid[] listIds)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, EmailNormalised = $"member-{id:N}@example.test", Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        foreach (var listId in listIds)
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Remove_DeletesOnlyThatListForThatPerson_AndRecordsAnAdminEvent()
    {
        var listA = await SeedListAsync();
        var listB = await SeedListAsync();
        var person = await SeedMemberAsync(listA, listB);
        var stranger = await SeedMemberAsync(listA);
        await using var ctx = fixture.CreateContext();

        var removed = await new MailingListMembershipAdminService(ctx).RemoveAsync(listA, [person], "admin-sub");

        Assert.Equal(1, removed);
        await using var check = fixture.CreateContext();
        Assert.False(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == person && s.MailingListId == listA));
        Assert.True(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == person && s.MailingListId == listB));
        Assert.True(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == stranger && s.MailingListId == listA));
        var evt = Assert.Single(await check.SubscriptionEvents
            .Where(e => e.MailingListId == listA && e.Kind == "Removed").ToListAsync());
        Assert.Equal(SubscriptionEventSources.Admin, evt.Source);
        Assert.Equal(person, evt.SubscriberId);
    }

    [Fact]
    public async Task Remove_WritesOneAuditEntry_WithIdsAndNoAddress()
    {
        var list = await SeedListAsync();
        var person = await SeedMemberAsync(list);
        await using var ctx = fixture.CreateContext();

        await new MailingListMembershipAdminService(ctx).RemoveAsync(list, [person], "admin-sub");

        await using var check = fixture.CreateContext();
        var audit = Assert.Single(await check.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.EntityId == list.ToString() && a.Action == "RemoveMember").ToListAsync());
        Assert.Equal("RemoveMember", audit.Action);
        Assert.Equal("admin-sub", audit.UserId);
        Assert.DoesNotContain("@", audit.NewValues);
    }

    [Fact]
    public async Task Remove_WithNothingToRemove_ReturnsZero_AndWritesNoAuditEntry()
    {
        var list = await SeedListAsync();
        var person = await SeedMemberAsync();
        await using var ctx = fixture.CreateContext();

        var removed = await new MailingListMembershipAdminService(ctx).RemoveAsync(list, [person], "admin-sub");

        Assert.Equal(0, removed);
        await using var check = fixture.CreateContext();
        Assert.False(await check.AuditEntries.AnyAsync(a => a.EntityId == list.ToString() && a.Action == "RemoveMember"));
    }

    // EnableRetryOnFailure runs the delegate again on the same context. The audit entry the failed
    // attempt added must not be saved a second time.
    [Fact]
    public async Task Remove_WhenTheFirstCommitIsRetried_WritesOneAuditEntry()
    {
        var list = await SeedListAsync();
        var person = await SeedMemberAsync(list);
        var interceptor = new FailFirstCommitInterceptor();

        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            await new MailingListMembershipAdminService(ctx).RemoveAsync(list, [person], "admin-sub");
        }

        Assert.Equal(2, interceptor.Commits);
        await using var check = fixture.CreateContext();
        Assert.Equal(1, await check.AuditEntries.CountAsync(a =>
            a.EntityType == "MailingList" && a.EntityId == list.ToString() && a.Action == "RemoveMember"));
        Assert.False(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == person && s.MailingListId == list));
    }

    // The audit says who was taken off, not who was asked for: an id with no membership on the list
    // was not removed and does not belong in the record.
    [Fact]
    public async Task Remove_AuditsOnlyTheIdsThatWereOnTheList()
    {
        var list = await SeedListAsync();
        var member = await SeedMemberAsync(list);
        var notAMember = await SeedMemberAsync();
        await using var ctx = fixture.CreateContext();

        var removed = await new MailingListMembershipAdminService(ctx).RemoveAsync(list, [member, notAMember], "admin-sub");

        Assert.Equal(1, removed);
        await using var check = fixture.CreateContext();
        var audit = Assert.Single(await check.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.EntityId == list.ToString() && a.Action == "RemoveMember").ToListAsync());
        Assert.Contains(member.ToString(), audit.NewValues);
        Assert.DoesNotContain(notAMember.ToString(), audit.NewValues);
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
    public async Task Remove_RevokesTheRemovedPersonsConfirmLinkForThatList_AndNoOneElses()
    {
        var listA = await SeedListAsync();
        var listB = await SeedListAsync();
        var person = await SeedMemberAsync(listA, listB);
        var stranger = await SeedMemberAsync(listA);
        var removedLink = await ConfirmLinkAsync(person, mailingListId: listA);
        var otherListLink = await ConfirmLinkAsync(person, mailingListId: listB);
        var strangersLink = await ConfirmLinkAsync(stranger, mailingListId: listA);
        await using (var ctx = fixture.CreateContext())
        {
            await new MailingListMembershipAdminService(ctx).RemoveAsync(listA, [person], "admin-sub");
        }

        Assert.True(await IsRevokedAsync(removedLink));
        Assert.False(await IsRevokedAsync(otherListLink));
        Assert.False(await IsRevokedAsync(strangersLink));
    }
}
