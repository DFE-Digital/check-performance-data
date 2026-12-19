using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The outbox tests "still follows" in SQL, just before it sends. The resend guard and the follow
/// welcome test it in LINQ, through StillSubscribed. The two must give the same answer for each
/// kind of subscriber: confirmed, unconfirmed, unfollowed and erased.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class StillSubscribedParityTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];

    public enum Kind { Confirmed, Unconfirmed, Unfollowed, Erased }

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = Guid.NewGuid().ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"parity-{slug}", Title = "Parity page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    [Theory]
    [InlineData(Kind.Confirmed, true)]
    [InlineData(Kind.Unconfirmed, false)]
    [InlineData(Kind.Unfollowed, false)]
    [InlineData(Kind.Erased, false)]
    public async Task TheLinqTestAndTheOutboxSqlGiveTheSameAnswer(Kind kind, bool expected)
    {
        var email = $"{Guid.NewGuid():N}@school.test";
        var recipient = await AddRecipientAsync(email, kind);

        await using var ctx = fixture.CreateContext();
        var linq = await ctx.PageSubscriptions
            .Where(p => p.PageNodeId == _pageId)
            .AnyAsync(StillSubscribed.PageFollowOn(email));

        // An erased subscriber has no row to join, so the recheck returns nothing: no send.
        var rechecked = await new NotificationOutbox(ctx).RecheckAsync(recipient);
        var sql = rechecked?.StillFollowing ?? false;

        Assert.Equal(expected, linq);
        Assert.Equal(linq, sql);
    }

    // A page-change send with one row for the address, already claimed, as RecheckAsync expects.
    private async Task<ClaimedRecipient> AddRecipientAsync(string email, Kind kind)
    {
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var recipientId = Guid.NewGuid();
        var claimToken = Guid.NewGuid();

        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = email, Origin = "SignedIn",
                ConfirmedAtUtc = kind == Kind.Unconfirmed ? null : DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            if (kind != Kind.Unfollowed)
            {
                ctx.PageSubscriptions.Add(new PageSubscription
                {
                    Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
                });
            }
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = NotificationSendKinds.PageChanged, PageNodeId = _pageId, Subject = "Changed",
                CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = recipientId, NotificationSendId = sendId, SubscriberId = subscriberId, Status = "Sending",
                Attempts = 1, ClaimedAtUtc = DateTime.UtcNow, ClaimToken = claimToken, SentToEmail = email,
                CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            if (kind == Kind.Erased) await EraseAsync(ctx, subscriberId);
        }

        return new ClaimedRecipient
        {
            RecipientId = recipientId, SendId = sendId, SubscriberId = subscriberId, Email = email,
            PageNodeId = _pageId, Kind = NotificationSendKinds.PageChanged, Attempts = 1, ClaimToken = claimToken
        };
    }

    // Erasure deletes the subscriber row and its follows. The send's row keeps no subscriber.
    private static async Task EraseAsync(PortalDbContext ctx, Guid subscriberId)
    {
        await ctx.NotificationSendRecipients.Where(r => r.SubscriberId == subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SubscriberId, (Guid?)null));
        await ctx.PageSubscriptions.Where(p => p.SubscriberId == subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == subscriberId).ExecuteDeleteAsync();
    }
}
