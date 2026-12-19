using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// "Clear all content" removes every page, so it also removes every page follow. The ledger must
/// record each of those removals, or the follower statistics keep counting followers of pages
/// that no longer exist.
/// </summary>
[Collection(nameof(ClearAllContentCollection))]
public sealed class ClearAllContentLedgerTests(PostgresFixture fixture)
{
    private async Task<(Guid PageId, Guid SubscriberId)> SeedFollowedPageAsync()
    {
        var pageId = Guid.NewGuid();
        var subscriberId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = $"clear-{pageId:N}", Path = $"clear-{pageId:N}", Title = "Followed page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return (pageId, subscriberId);
    }

    [Fact]
    public async Task ClearingAllContent_RecordsARemovedEventForEveryPageFollow()
    {
        var first = await SeedFollowedPageAsync();
        var second = await SeedFollowedPageAsync();

        await using (var ctx = fixture.CreateContext())
        {
            await new PageNodeRepository(ctx).TruncateAllContentAsync();
        }

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.PageSubscriptions.AnyAsync());
        Assert.False(await verify.PageNodes.IgnoreQueryFilters().AnyAsync());
        foreach (var (pageId, subscriberId) in new[] { first, second })
        {
            var removed = await verify.SubscriptionEvents.SingleAsync(e =>
                e.PageNodeId == pageId && e.SubscriberId == subscriberId && e.Kind == "Removed");
            Assert.Equal(SubscriptionEventSources.Admin, removed.Source);
        }
    }
}
