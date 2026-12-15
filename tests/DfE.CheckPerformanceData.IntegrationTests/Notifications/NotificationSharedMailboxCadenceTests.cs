using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Two accounts on one mailbox follow the same page with different cadences. The mailbox gets one
/// email, held when either account chose a summary, Daily before Weekly. The held change hangs off
/// the follow of the account whose cadence won, so the summary of that cadence takes it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationSharedMailboxCadenceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly string _address = $"shared-{Guid.NewGuid():N}@school.test";
    private readonly List<Guid> _subscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"shared-cadence-{slug}", Title = "Shared cadence page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationDigestItems.Where(i => sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // A signed-in account on the shared mailbox that follows the page. An earlier account wins the
    // usual tie-break, so the first account added is the one kept when cadence does not decide.
    private async Task<(Guid SubscriberId, Guid FollowId)> AccountAsync(string cadence, int minutesAgo)
    {
        var id = Guid.NewGuid();
        var followId = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = _address, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-minutesAgo),
            DigestCadence = cadence
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = followId, SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return (id, followId);
    }

    private async Task<Guid> EnqueueAsync()
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null))!.Value;
    }

    [Theory]
    [InlineData(DigestCadence.Immediate, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Weekly, DigestCadence.Daily)]
    public async Task Enqueue_HoldsTheMailForTheAccountWhoseCadenceWins(string olderCadence, string newerCadence)
    {
        var older = await AccountAsync(olderCadence, minutesAgo: 60);
        var newer = await AccountAsync(newerCadence, minutesAgo: 1);

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        var rows = await verify.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.Status == "Pending");
        var held = Assert.Single(rows, r => r.SkipReason == NotificationRecipientStates.HeldForDigest);
        Assert.Equal(newer.SubscriberId, held.SubscriberId);
        Assert.Equal(older.SubscriberId, Assert.Single(rows, r => r.SkipReason == "DuplicateAddress").SubscriberId);
        var item = Assert.Single(await verify.NotificationDigestItems.Where(i => i.NotificationSendId == sendId).ToListAsync());
        Assert.Equal(newer.FollowId, item.PageSubscriptionId);
        Assert.Equal(1, (await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).RecipientCount);
    }

    [Fact]
    public async Task Enqueue_BothImmediate_EmailsTheOlderAccountAtOnce()
    {
        var older = await AccountAsync(DigestCadence.Immediate, minutesAgo: 60);
        await AccountAsync(DigestCadence.Immediate, minutesAgo: 1);

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        var pending = await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.Status == "Pending");
        Assert.Equal(older.SubscriberId, pending.SubscriberId);
        Assert.Empty(await verify.NotificationDigestItems.Where(i => i.NotificationSendId == sendId).ToListAsync());
    }
}
