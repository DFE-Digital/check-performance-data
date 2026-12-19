using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A person who asked for a daily or weekly summary is not emailed when a page changes. The send
/// still writes them a row, so its counts and history stay true, and one digest item records the
/// change for the summary. Anything that ends the follow ends the item.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDigestHoldTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _otherPageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        foreach (var id in new[] { _pageId, _otherPageId })
        {
            var slug = id.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = id, Segment = slug, Path = $"digest-hold-{slug}", Title = "Digest hold page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var pages = new[] { _pageId, _otherPageId };
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && pages.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _digestSendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => pages.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> FollowerAsync(string cadence, Guid? pageId = null, Guid? existing = null)
    {
        var id = existing ?? Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        if (existing is null)
        {
            _subscriberIds.Add(id);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"{id:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                DigestCadence = cadence
            });
        }
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId ?? _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> EnqueueAsync(Guid? versionId = null, Guid? pageId = null)
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            pageId ?? _pageId, "Page updated", null, "editor", null, pageNodeVersionId: versionId))!.Value;
    }

    private Task<List<NotificationDigestItem>> ItemsAsync(Guid sendId) =>
        fixture.CreateContext().NotificationDigestItems.Where(i => i.NotificationSendId == sendId).ToListAsync();

    [Theory]
    [InlineData("Daily")]
    [InlineData("Weekly")]
    public async Task Enqueue_DigestSubscriber_GetsAHeldRowAndOneDigestItem(string cadence)
    {
        var id = await FollowerAsync(cadence);

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(id, row.SubscriberId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("HeldForDigest", row.SkipReason);
        var item = Assert.Single(await ItemsAsync(sendId));
        Assert.Null(item.DigestRecipientId);
        Assert.Equal(
            await verify.PageSubscriptions.Where(s => s.SubscriberId == id).Select(s => s.Id).SingleAsync(),
            item.PageSubscriptionId);
    }

    [Fact]
    public async Task Enqueue_ImmediateSubscriber_IsUnchanged()
    {
        await FollowerAsync("Immediate");

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Null(row.SkipReason);
        Assert.Empty(await ItemsAsync(sendId));
    }

    [Fact]
    public async Task Enqueue_Mixed_RecipientCountCountsEveryone()
    {
        await FollowerAsync("Immediate");
        await FollowerAsync("Daily");
        await FollowerAsync("Weekly");

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        Assert.Equal(3, (await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).RecipientCount);
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
        Assert.Equal(2, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId && r.SkipReason == "HeldForDigest"));
        Assert.Equal(2, (await ItemsAsync(sendId)).Count);
    }

    [Fact]
    public async Task Enqueue_EveryoneHeld_SendIsNotFinishedUntilGathered()
    {
        await FollowerAsync("Daily");

        var sendId = await EnqueueAsync();

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Drain_OfTheImmediateRows_LeavesTheSendOpenWhileItemsWait()
    {
        await FollowerAsync("Immediate");
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();

        await using var ctx = fixture.CreateContext();
        var sut = new NotificationOutbox(ctx);
        var claimed = Assert.Single((await sut.ClaimAsync(10, int.MaxValue)).Recipients, c => c.SendId == sendId);
        await sut.MarkSentAsync(claimed, "notify-1", mocked: false);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Enqueue_SameVersionTwice_StillRefusedByTheUniqueIndex()
    {
        await FollowerAsync("Daily");
        var version = Guid.NewGuid();
        await EnqueueAsync(version);

        await Assert.ThrowsAnyAsync<Exception>(() => EnqueueAsync(version));

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.NotificationSends.CountAsync(s => s.PageNodeVersionId == version));
        Assert.Equal(1, await verify.NotificationDigestItems.CountAsync(
            i => verify.NotificationSends.Any(s => s.Id == i.NotificationSendId && s.PageNodeVersionId == version)));
    }

    [Fact]
    public async Task Cancel_DeletesUngatheredItems_AndMarksTheirRowsSendCancelled()
    {
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();

        await using var ctx = fixture.CreateContext();
        var outcome = await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");

        Assert.Equal(SendStopResult.Stopped, outcome.Result);
        await using var verify = fixture.CreateContext();
        Assert.Empty(await ItemsAsync(sendId));
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("SendCancelled", row.SkipReason);
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Cancel_LeavesAnItemThatIsAlreadyGathered()
    {
        await FollowerAsync("Daily");
        await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();
        Guid keptItemId;
        await using (var seed = fixture.CreateContext())
        {
            // A digest send and recipient row that one of the two items already points at.
            var digestSendId = Guid.NewGuid();
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = digestSendId, Kind = "DailyDigest", Subject = "Digest", CreatedAtUtc = DateTime.UtcNow
            });
            var digestRow = new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = digestSendId, Status = "Sent", CreatedAtUtc = DateTime.UtcNow
            };
            seed.NotificationSendRecipients.Add(digestRow);
            await seed.SaveChangesAsync();
            var item = await seed.NotificationDigestItems.Where(i => i.NotificationSendId == sendId).FirstAsync();
            item.DigestRecipientId = digestRow.Id;
            keptItemId = item.Id;
            await seed.SaveChangesAsync();
            _digestSendIds.Add(digestSendId);
        }

        await using var ctx = fixture.CreateContext();
        await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");

        await using var verify = fixture.CreateContext();
        var left = Assert.Single(await ItemsAsync(sendId));
        Assert.Equal(keptItemId, left.Id);
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.SkipReason == "SendCancelled"));
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.SkipReason == "HeldForDigest"));
    }

    private readonly List<Guid> _digestSendIds = [];

    [Fact]
    public async Task Unfollow_DeletesThePendingItem()
    {
        var id = await FollowerAsync("Daily");
        var other = await FollowerAsync("Daily");
        var sendId = await EnqueueAsync();

        await using var ctx = fixture.CreateContext();
        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnfollowPageAsync($"dsi-{id:N}", _pageId);

        await using var verify = fixture.CreateContext();
        var left = Assert.Single(await ItemsAsync(sendId));
        Assert.Equal(other, await verify.PageSubscriptions
            .Where(s => s.Id == left.PageSubscriptionId).Select(s => s.SubscriberId).SingleAsync());
    }

    [Theory]
    [InlineData(SubscriberTokenScope.UnsubscribePage)]
    [InlineData(SubscriberTokenScope.UnsubscribeAllPages)]
    [InlineData(SubscriberTokenScope.UnsubscribeAll)]
    public async Task OneClickUnsubscribe_DeletesThePendingItem(SubscriberTokenScope scope)
    {
        var id = await FollowerAsync("Weekly");
        var sendId = await EnqueueAsync();
        string token;
        await using (var mint = fixture.CreateContext())
        {
            token = await new SubscriberTokenService(mint, new Fixtures.StubSettingService()).MintAsync(
                id, scope, pageNodeId: scope == SubscriberTokenScope.UnsubscribePage ? _pageId : null);
        }

        await using var ctx = fixture.CreateContext();
        Assert.True(await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RedeemAsync(token));

        Assert.Empty(await ItemsAsync(sendId));
    }

    [Fact]
    public async Task StopEverything_DeletesThePendingItems()
    {
        var id = await FollowerAsync("Daily");
        await FollowerAsync("Daily", _otherPageId, existing: id);
        var first = await EnqueueAsync();
        var second = await EnqueueAsync(pageId: _otherPageId);

        await using var ctx = fixture.CreateContext();
        Assert.Equal(2, await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnsubscribeFromEverythingAsync($"dsi-{id:N}"));

        Assert.Empty(await ItemsAsync(first));
        Assert.Empty(await ItemsAsync(second));
    }
}
